namespace ParityKit
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Erasure coding for streams of any length. Memory use depends on the chunk size and the number of shards, not on the length
    /// of the data.
    /// </summary>
    /// <remarks>
    /// Data is cut into stripes of <see cref="ErasureCoder.DataShards"/> chunks. Shard i holds chunk i of every stripe, one after
    /// the other, without headers. The chunks of the last stripe are shortened to the bytes that are left, divided by the number
    /// of data shards and rounded up, and the end of that stripe is filled with zeros. The length of the data is not stored, so
    /// keep it, together with the numbers of shards and the chunk size.
    /// Instances are thread-safe. Each call needs streams of its own.
    /// </remarks>
    public class ErasureStreamCoder
    {
        #region Public-Members

        /// <summary>
        /// The erasure coder in use.
        /// </summary>
        public ErasureCoder Coder
        {
            get { return _Coder; }
        }

        /// <summary>
        /// The number of bytes that a full stripe has in each shard.
        /// </summary>
        public int ChunkBytes
        {
            get { return _ChunkBytes; }
        }

        #endregion

        #region Private-Members

        private const int _MaximumChunkBytes = 64 * 1024 * 1024;
        private readonly ErasureCoder _Coder;
        private readonly int _ChunkBytes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="coder">The erasure coder to use.</param>
        /// <param name="chunkBytes">The number of bytes that a full stripe has in each shard. Default 1 MiB, minimum 1, maximum
        /// 64 MiB. Each call needs buffers of this size for every shard.</param>
        /// <exception cref="ArgumentNullException">Thrown when the coder is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the chunk size is out of range.</exception>
        public ErasureStreamCoder(ErasureCoder coder, int chunkBytes = 1024 * 1024)
        {
            ArgumentNullException.ThrowIfNull(coder);
            if (chunkBytes < 1 || chunkBytes > _MaximumChunkBytes)
                throw new ArgumentOutOfRangeException(nameof(chunkBytes), chunkBytes, "A chunk must be 1 byte to 64 MiB.");

            _Coder = coder;
            _ChunkBytes = chunkBytes;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The length of each shard for data of a given length.
        /// </summary>
        /// <param name="dataLength">The length of the data in bytes. Minimum 0.</param>
        /// <returns>The length of each shard in bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the length is negative.</exception>
        public long GetShardLength(long dataLength)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(dataLength);
            long stripeBytes = (long)_ChunkBytes * _Coder.DataShards;
            return ((dataLength / stripeBytes) * _ChunkBytes) + _Coder.GetShardLength(dataLength % stripeBytes);
        }

        /// <summary>
        /// Read data to its end and write all shards.
        /// </summary>
        /// <param name="input">The data.</param>
        /// <param name="outputs">One stream for each shard, data shards first. They are written at the same time, so they must be
        /// different streams. They are neither flushed nor closed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The length of the data in bytes. Keep it: decoding needs it.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the number of streams is wrong or one is null.</exception>
        public async Task<long> EncodeAsync(Stream input, IReadOnlyList<Stream> outputs, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(input);
            CheckStreams(outputs, nameof(outputs));

            for (int i = 0; i < outputs.Count; i++)
            {
                if (outputs[i] == null) throw new ArgumentException("The stream of shard " + i + " is null.", nameof(outputs));
            }

            int dataShards = _Coder.DataShards;
            byte[][] buffers = RentBuffers(_Coder.TotalShards);
            Task[] writes = new Task[outputs.Count];
            long total = 0;

            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    long stripeBytes = 0;

                    for (int i = 0; i < dataShards; i++)
                    {
                        int read = await input.ReadAtLeastAsync(buffers[i].AsMemory(0, _ChunkBytes), _ChunkBytes, false, token).ConfigureAwait(false);
                        stripeBytes += read;
                        if (read < _ChunkBytes) break;
                    }

                    if (stripeBytes == 0) break;
                    total += stripeBytes;

                    int chunk = (int)_Coder.GetShardLength(stripeBytes);
                    if (stripeBytes < (long)_ChunkBytes * dataShards) Compact(buffers, stripeBytes, chunk);

                    _Coder.Encode(Readable(buffers, 0, dataShards, chunk), Writable(buffers, dataShards, _Coder.ParityShards, chunk));
                    for (int i = 0; i < writes.Length; i++) writes[i] = WriteAsync(outputs[i], buffers[i].AsMemory(0, chunk), token);
                    await Task.WhenAll(writes).ConfigureAwait(false);

                    if (stripeBytes < (long)_ChunkBytes * dataShards) break;
                }

                return total;
            }
            finally
            {
                ReturnBuffers(buffers);
            }
        }

        /// <summary>
        /// Write the original data from any sufficient set of shards.
        /// </summary>
        /// <param name="inputs">One stream for each shard, data shards first, with null for each missing one. Data shards are
        /// preferred, and no more than <see cref="ErasureCoder.DataShards"/> streams are read. They are read at the same time, so
        /// they must be different streams.</param>
        /// <param name="output">Receives the data. It is neither flushed nor closed.</param>
        /// <param name="dataLength">The length of the data in bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that completes when the data is written.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the number of streams is wrong.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the length is negative.</exception>
        /// <exception cref="InsufficientShardsException">Thrown when too few shards are present.</exception>
        /// <exception cref="EndOfStreamException">Thrown when a shard is shorter than the length of the data calls for.</exception>
        public async Task DecodeAsync(IReadOnlyList<Stream?> inputs, Stream output, long dataLength, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(output);
            int[] sources = ChooseSources(inputs, dataLength);
            int dataShards = _Coder.DataShards;
            List<int> missing = new List<int>();

            for (int i = 0; i < dataShards; i++)
            {
                if (inputs[i] == null) missing.Add(i);
            }

            byte[][] buffers = RentBuffers(_Coder.TotalShards);

            try
            {
                long remaining = dataLength;

                while (remaining > 0)
                {
                    long stripeBytes = Math.Min(remaining, (long)_ChunkBytes * dataShards);
                    int chunk = (int)_Coder.GetShardLength(stripeBytes);
                    await ReadStripeAsync(inputs, sources, buffers, chunk, token).ConfigureAwait(false);
                    if (missing.Count > 0) RecoverStripe(sources, missing, buffers, chunk);

                    long unwritten = stripeBytes;

                    for (int i = 0; i < dataShards && unwritten > 0; i++)
                    {
                        int count = (int)Math.Min(chunk, unwritten);
                        await output.WriteAsync(buffers[i].AsMemory(0, count), token).ConfigureAwait(false);
                        unwritten -= count;
                    }

                    remaining -= stripeBytes;
                }
            }
            finally
            {
                ReturnBuffers(buffers);
            }
        }

        /// <summary>
        /// Write lost shards again from any sufficient set of the others.
        /// </summary>
        /// <param name="inputs">One stream for each shard, data shards first, with null for each missing one. They are read at the
        /// same time, so they must be different streams.</param>
        /// <param name="outputs">One entry for each shard, with a stream for each shard to write and null for the others. They are
        /// written at the same time, so they must be different streams. They are neither flushed nor closed.</param>
        /// <param name="dataLength">The length of the data in bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that completes when the shards are written.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the number of streams is wrong, or a shard has both an input and an
        /// output.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the length is negative.</exception>
        /// <exception cref="InsufficientShardsException">Thrown when too few shards are present.</exception>
        /// <exception cref="EndOfStreamException">Thrown when a shard is shorter than the length of the data calls for.</exception>
        public async Task RebuildAsync(IReadOnlyList<Stream?> inputs, IReadOnlyList<Stream?> outputs, long dataLength, CancellationToken token = default)
        {
            int[] sources = ChooseSources(inputs, dataLength);
            CheckStreams(outputs, nameof(outputs));
            List<int> targets = new List<int>();

            for (int i = 0; i < outputs.Count; i++)
            {
                if (outputs[i] == null) continue;
                if (inputs[i] != null) throw new ArgumentException("Shard " + i + " has both an input and an output.", nameof(outputs));
                targets.Add(i);
            }

            if (targets.Count == 0) return;
            byte[][] buffers = RentBuffers(_Coder.TotalShards);
            Task[] writes = new Task[targets.Count];

            try
            {
                long remaining = dataLength;

                while (remaining > 0)
                {
                    long stripeBytes = Math.Min(remaining, (long)_ChunkBytes * _Coder.DataShards);
                    int chunk = (int)_Coder.GetShardLength(stripeBytes);
                    await ReadStripeAsync(inputs, sources, buffers, chunk, token).ConfigureAwait(false);
                    RecoverStripe(sources, targets, buffers, chunk);

                    for (int i = 0; i < writes.Length; i++)
                        writes[i] = WriteAsync(outputs[targets[i]]!, buffers[targets[i]].AsMemory(0, chunk), token);

                    await Task.WhenAll(writes).ConfigureAwait(false);
                    remaining -= stripeBytes;
                }
            }
            finally
            {
                ReturnBuffers(buffers);
            }
        }

        #endregion

        #region Private-Methods

        private byte[][] RentBuffers(int count)
        {
            byte[][] buffers = new byte[count][];
            for (int i = 0; i < count; i++) buffers[i] = ArrayPool<byte>.Shared.Rent(_ChunkBytes);
            return buffers;
        }

        private static void ReturnBuffers(byte[][] buffers)
        {
            foreach (byte[] buffer in buffers) ArrayPool<byte>.Shared.Return(buffer);
        }

        // The async methods turn an exception that a stream throws at once into a failed task, so every started operation is
        // awaited before its buffer goes back to the pool.
        private static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> buffer, CancellationToken token)
        {
            await stream.WriteAsync(buffer, token).ConfigureAwait(false);
        }

        private static async Task ReadAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
        {
            await stream.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
        }

        private static async Task ReadStripeAsync(IReadOnlyList<Stream?> inputs, int[] sources, byte[][] buffers, int chunk, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Task[] reads = new Task[sources.Length];
            for (int i = 0; i < reads.Length; i++) reads[i] = ReadAsync(inputs[sources[i]]!, buffers[sources[i]].AsMemory(0, chunk), token);
            await Task.WhenAll(reads).ConfigureAwait(false);
        }

        private void RecoverStripe(int[] sources, List<int> targets, byte[][] buffers, int chunk)
        {
            ReadOnlyMemory<byte>[] available = new ReadOnlyMemory<byte>[sources.Length];
            Memory<byte>[] recovered = new Memory<byte>[targets.Count];
            for (int i = 0; i < available.Length; i++) available[i] = buffers[sources[i]].AsMemory(0, chunk);
            for (int i = 0; i < recovered.Length; i++) recovered[i] = buffers[targets[i]].AsMemory(0, chunk);
            _Coder.Recover(sources, available, targets, recovered);
        }

        private static ReadOnlyMemory<byte>[] Readable(byte[][] buffers, int first, int count, int chunk)
        {
            ReadOnlyMemory<byte>[] result = new ReadOnlyMemory<byte>[count];
            for (int i = 0; i < count; i++) result[i] = buffers[first + i].AsMemory(0, chunk);
            return result;
        }

        private static Memory<byte>[] Writable(byte[][] buffers, int first, int count, int chunk)
        {
            Memory<byte>[] result = new Memory<byte>[count];
            for (int i = 0; i < count; i++) result[i] = buffers[first + i].AsMemory(0, chunk);
            return result;
        }

        // Spread a short last stripe, which was read into full chunks, over shorter chunks, and fill the end with zeros.
        // Bytes only ever move to a later chunk or within their own, so the last chunk is built first. A shorter chunk takes its
        // bytes from at most two full ones. The second may be its own buffer, so that part is copied before the first one.
        private void Compact(byte[][] buffers, long stripeBytes, int chunk)
        {
            for (int target = _Coder.DataShards - 1; target >= 0; target--)
            {
                long start = (long)target * chunk;
                int count = (int)Math.Clamp(stripeBytes - start, 0, chunk);
                int source = (int)(start / _ChunkBytes);
                int offset = (int)(start % _ChunkBytes);
                int first = Math.Min(count, _ChunkBytes - offset);

                if (count > first) Buffer.BlockCopy(buffers[source + 1], 0, buffers[target], first, count - first);
                Buffer.BlockCopy(buffers[source], offset, buffers[target], 0, first);
                Array.Clear(buffers[target], count, chunk - count);
            }
        }

        private int[] ChooseSources(IReadOnlyList<Stream?> inputs, long dataLength)
        {
            CheckStreams(inputs, nameof(inputs));
            ArgumentOutOfRangeException.ThrowIfNegative(dataLength);
            List<int> sources = new List<int>();

            for (int i = 0; i < inputs.Count && sources.Count < _Coder.DataShards; i++)
            {
                if (inputs[i] != null) sources.Add(i);
            }

            if (sources.Count < _Coder.DataShards) throw new InsufficientShardsException(_Coder.DataShards, sources.Count);
            return sources.ToArray();
        }

        private void CheckStreams(IReadOnlyList<Stream?> streams, string name)
        {
            ArgumentNullException.ThrowIfNull(streams, name);
            if (streams.Count != _Coder.TotalShards)
                throw new ArgumentException("There must be " + _Coder.TotalShards + " streams, but there are " + streams.Count + ".", name);
        }

        #endregion
    }
}
