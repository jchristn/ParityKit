namespace ParityKit
{
    using System;
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Collections.Generic;

    /// <summary>
    /// Systematic Reed-Solomon erasure coder. It computes parity shards from data shards, and recovers any missing shards from
    /// any <see cref="DataShards"/> of the <see cref="TotalShards"/> shards.
    /// Shards 0 to <see cref="DataShards"/> - 1 hold the data unchanged, and the parity shards follow.
    /// </summary>
    /// <remarks>
    /// Instances are thread-safe, and one instance is meant to be shared. Calls must not work on the same output buffers at the
    /// same time. The coder does not notice a shard whose bytes are wrong: keep a checksum of each shard and treat a shard that
    /// fails its checksum as missing.
    /// </remarks>
    public class ErasureCoder
    {
        #region Public-Members

        /// <summary>
        /// The largest supported number of shards, data and parity together: 256.
        /// </summary>
        public static int MaximumShards
        {
            get { return _MaximumShards; }
        }

        /// <summary>
        /// The vector instructions in use on this machine.
        /// </summary>
        public static AccelerationEnum Acceleration
        {
            get { return GaloisKernel.Acceleration; }
        }

        /// <summary>
        /// The number of data shards.
        /// </summary>
        public int DataShards
        {
            get { return _DataShards; }
        }

        /// <summary>
        /// The number of parity shards, which is also the number of shards that may be lost.
        /// </summary>
        public int ParityShards
        {
            get { return _ParityShards; }
        }

        /// <summary>
        /// The number of data and parity shards together.
        /// </summary>
        public int TotalShards
        {
            get { return _DataShards + _ParityShards; }
        }

        /// <summary>
        /// How many decode matrices to keep, one for each set of shards that was decoded from. Default 256, minimum 0 (keep
        /// none), maximum 65536. When the cache is full it is emptied. A matrix takes about <see cref="DataShards"/> squared
        /// bytes.
        /// </summary>
        public int DecodeCacheCapacity
        {
            get { return _DecodeCacheCapacity; }
            set { _DecodeCacheCapacity = Math.Clamp(value, 0, 65536); }
        }

        #endregion

        #region Private-Members

        private const int _MaximumShards = 256;
        private const int _BlockBytes = 16384;
        private readonly int _DataShards;
        private readonly int _ParityShards;
        private readonly byte[][] _Generator;
        private readonly ConcurrentDictionary<string, byte[][]> _DecodeCache = new ConcurrentDictionary<string, byte[][]>();
        private volatile int _DecodeCacheCapacity = 256;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataShards">The number of data shards. Minimum 1.</param>
        /// <param name="parityShards">The number of parity shards. Minimum 1. Data and parity shards together must not exceed
        /// 256.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when a number of shards is out of range.</exception>
        public ErasureCoder(int dataShards, int parityShards)
        {
            if (dataShards < 1 || dataShards > _MaximumShards - 1)
                throw new ArgumentOutOfRangeException(nameof(dataShards), dataShards, "There must be 1 to 255 data shards.");
            if (parityShards < 1 || parityShards > _MaximumShards - dataShards)
                throw new ArgumentOutOfRangeException(nameof(parityShards), parityShards, "There must be at least 1 parity shard, and at most 256 shards in total.");

            _DataShards = dataShards;
            _ParityShards = parityShards;
            _Generator = new byte[dataShards + parityShards][];
            for (int i = 0; i < _Generator.Length; i++) _Generator[i] = CauchyMatrix.BuildRow(i, dataShards);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The length that each shard has when data of a given length is split: the length divided by the number of data shards,
        /// rounded up.
        /// </summary>
        /// <param name="dataLength">The length of the data in bytes. Minimum 0.</param>
        /// <returns>The length of each shard in bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the length is negative.</exception>
        public long GetShardLength(long dataLength)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(dataLength);
            return (dataLength / _DataShards) + (dataLength % _DataShards == 0 ? 0 : 1);
        }

        /// <summary>
        /// Copy data into new shards and compute the parity shards. The end of the last data shards is filled with zeros. Keep
        /// the length of the data, because <see cref="Join(IReadOnlyList{byte[]}, int)"/> needs it.
        /// </summary>
        /// <param name="data">The data. May be empty.</param>
        /// <returns>All shards, data first.</returns>
        public byte[][] Split(ReadOnlySpan<byte> data)
        {
            int length = (int)GetShardLength(data.Length);
            byte[][] shards = new byte[TotalShards][];

            for (int i = 0; i < shards.Length; i++)
            {
                shards[i] = new byte[length];
                if (i >= _DataShards) continue;
                long start = (long)i * length;
                if (start >= data.Length) continue;
                data.Slice((int)start, Math.Min(length, data.Length - (int)start)).CopyTo(shards[i]);
            }

            Encode(shards);
            return shards;
        }

        /// <summary>
        /// Put the data of the data shards back together. Parity shards are ignored.
        /// </summary>
        /// <param name="shards">At least <see cref="DataShards"/> shards, in order, with no data shard missing.</param>
        /// <param name="dataLength">The length of the original data in bytes.</param>
        /// <returns>The data.</returns>
        /// <exception cref="ArgumentNullException">Thrown when the list is null.</exception>
        /// <exception cref="ArgumentException">Thrown when a data shard is missing or the shards differ in length.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the length is negative or more than the shards hold.</exception>
        public byte[] Join(IReadOnlyList<byte[]> shards, int dataLength)
        {
            ArgumentNullException.ThrowIfNull(shards);
            ArgumentOutOfRangeException.ThrowIfNegative(dataLength);
            if (shards.Count < _DataShards)
                throw new ArgumentException("There are " + shards.Count + " shards, but joining needs the " + _DataShards + " data shards.", nameof(shards));

            for (int i = 0; i < _DataShards; i++)
            {
                if (shards[i] == null) throw new ArgumentException("Data shard " + i + " is missing. Reconstruct it first.", nameof(shards));
                if (shards[i].Length != shards[0].Length) throw new ArgumentException("Shard " + i + " differs in length from shard 0.", nameof(shards));
            }

            if (dataLength > (long)_DataShards * shards[0].Length)
                throw new ArgumentOutOfRangeException(nameof(dataLength), dataLength, "The data shards hold fewer bytes than that.");

            byte[] data = new byte[dataLength];
            int written = 0;

            for (int i = 0; i < _DataShards && written < dataLength; i++)
            {
                int count = Math.Min(shards[i].Length, dataLength - written);
                shards[i].AsSpan(0, count).CopyTo(data.AsSpan(written));
                written += count;
            }

            return data;
        }

        /// <summary>
        /// Compute the parity shards from the data shards.
        /// </summary>
        /// <param name="shards">All shards, data first, all with the same length. The parity shards are overwritten.</param>
        /// <exception cref="ArgumentNullException">Thrown when the list is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the number of shards is wrong, a shard is missing, or the shards differ
        /// in length.</exception>
        public void Encode(IReadOnlyList<byte[]> shards)
        {
            int length = CheckShards(shards);
            ReadOnlyMemory<byte>[] sources = new ReadOnlyMemory<byte>[_DataShards];
            Memory<byte>[] targets = new Memory<byte>[_ParityShards];
            for (int i = 0; i < _DataShards; i++) sources[i] = shards[i];
            for (int i = 0; i < _ParityShards; i++) targets[i] = shards[_DataShards + i];
            Transform(_Generator, _DataShards, sources, targets, length);
        }

        /// <summary>
        /// Compute the parity shards from the data shards, in buffers of any kind.
        /// </summary>
        /// <param name="data">The data shards, all with the same length.</param>
        /// <param name="parity">The parity shards, with the same length as the data shards. They are overwritten, and must not
        /// overlap the data or each other.</param>
        /// <exception cref="ArgumentNullException">Thrown when a list is null.</exception>
        /// <exception cref="ArgumentException">Thrown when a number of shards is wrong or the shards differ in length.</exception>
        public void Encode(IReadOnlyList<ReadOnlyMemory<byte>> data, IReadOnlyList<Memory<byte>> parity)
        {
            int length = CheckBuffers(data, nameof(data), _DataShards, parity, nameof(parity), _ParityShards);
            Transform(_Generator, _DataShards, data, parity, length);
        }

        /// <summary>
        /// Check that the parity shards belong to the data shards. A result of false means that at least one shard is wrong, but
        /// not which one.
        /// </summary>
        /// <param name="shards">All shards, data first, all with the same length.</param>
        /// <returns>True if the parity shards belong to the data shards.</returns>
        /// <exception cref="ArgumentNullException">Thrown when the list is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the number of shards is wrong, a shard is missing, or the shards differ
        /// in length.</exception>
        public bool Verify(IReadOnlyList<byte[]> shards)
        {
            int length = CheckShards(shards);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_BlockBytes);

            try
            {
                for (int offset = 0; offset < length; offset += _BlockBytes)
                {
                    int count = Math.Min(_BlockBytes, length - offset);
                    Span<byte> expected = buffer.AsSpan(0, count);

                    for (int parity = _DataShards; parity < TotalShards; parity++)
                    {
                        expected.Clear();
                        for (int i = 0; i < _DataShards; i++)
                            GaloisKernel.MultiplyAdd(_Generator[parity][i], shards[i].AsSpan(offset, count), expected);
                        if (!expected.SequenceEqual(shards[parity].AsSpan(offset, count))) return false;
                    }
                }

                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>
        /// Recover all missing shards.
        /// </summary>
        /// <param name="shards">All shards, data first, with null for each missing one. Missing shards are filled in with new
        /// arrays. Shards that are present are not changed.</param>
        /// <exception cref="ArgumentNullException">Thrown when the array is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the number of shards is wrong or the shards differ in length.</exception>
        /// <exception cref="InsufficientShardsException">Thrown when fewer than <see cref="DataShards"/> shards are
        /// present.</exception>
        public void Reconstruct(byte[]?[] shards)
        {
            ReconstructFirst(shards, TotalShards);
        }

        /// <summary>
        /// Recover the missing data shards and leave missing parity shards null. It takes less work than
        /// <see cref="Reconstruct(byte[][])"/> when only the data is needed.
        /// </summary>
        /// <param name="shards">All shards, data first, with null for each missing one. Missing data shards are filled in with new
        /// arrays. Shards that are present are not changed.</param>
        /// <exception cref="ArgumentNullException">Thrown when the array is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the number of shards is wrong or the shards differ in length.</exception>
        /// <exception cref="InsufficientShardsException">Thrown when fewer than <see cref="DataShards"/> shards are
        /// present.</exception>
        public void ReconstructData(byte[]?[] shards)
        {
            ReconstructFirst(shards, _DataShards);
        }

        /// <summary>
        /// Compute chosen shards from chosen other shards, in buffers of any kind. The buffers may hold any byte range of the
        /// shards, as long as it is the same range in each, so a small part of a large lost shard can be read without the rest.
        /// </summary>
        /// <param name="sourceIndexes">The indexes of the available shards, in any order, without repeats. At least
        /// <see cref="DataShards"/> are needed. If there are more, the first ones in the list are used.</param>
        /// <param name="sources">The available shards, in the order of their indexes.</param>
        /// <param name="targetIndexes">The indexes of the shards to compute. They may be data or parity shards.</param>
        /// <param name="targets">The buffers to fill, in the order of their indexes. They are overwritten, and must not overlap the
        /// sources or each other.</param>
        /// <exception cref="ArgumentNullException">Thrown when a list is null.</exception>
        /// <exception cref="ArgumentException">Thrown when an index is out of range or repeated, the lists differ in length, or
        /// the buffers differ in length.</exception>
        /// <exception cref="InsufficientShardsException">Thrown when fewer than <see cref="DataShards"/> shards are
        /// given.</exception>
        public void Recover(
            IReadOnlyList<int> sourceIndexes,
            IReadOnlyList<ReadOnlyMemory<byte>> sources,
            IReadOnlyList<int> targetIndexes,
            IReadOnlyList<Memory<byte>> targets)
        {
            ArgumentNullException.ThrowIfNull(sourceIndexes);
            ArgumentNullException.ThrowIfNull(targetIndexes);
            int length = CheckBuffers(sources, nameof(sources), sourceIndexes.Count, targets, nameof(targets), targetIndexes.Count);
            CheckIndexes(sourceIndexes, nameof(sourceIndexes));
            CheckIndexes(targetIndexes, nameof(targetIndexes));
            if (sourceIndexes.Count < _DataShards) throw new InsufficientShardsException(_DataShards, sourceIndexes.Count);
            if (targetIndexes.Count == 0) return;

            byte[][] decode = GetDecodeMatrix(sourceIndexes);
            byte[][] rows = new byte[targetIndexes.Count][];

            for (int i = 0; i < rows.Length; i++)
            {
                int target = targetIndexes[i];

                if (target < _DataShards)
                {
                    rows[i] = decode[target];
                    continue;
                }

                rows[i] = new byte[_DataShards];
                for (int j = 0; j < _DataShards; j++)
                    GaloisKernel.MultiplyAdd(_Generator[target][j], decode[j], rows[i]);
            }

            Transform(rows, 0, sources, targets, length);
        }

        #endregion

        #region Private-Methods

        private void Transform(
            byte[][] rows,
            int firstRow,
            IReadOnlyList<ReadOnlyMemory<byte>> sources,
            IReadOnlyList<Memory<byte>> targets,
            int length)
        {
            // Small blocks keep the sources in the processor's cache while every target is computed from them.
            for (int offset = 0; offset < length; offset += _BlockBytes)
            {
                int count = Math.Min(_BlockBytes, length - offset);

                for (int i = 0; i < targets.Count; i++)
                {
                    byte[] row = rows[firstRow + i];
                    Span<byte> target = targets[i].Span.Slice(offset, count);
                    target.Clear();
                    for (int j = 0; j < _DataShards; j++)
                        GaloisKernel.MultiplyAdd(row[j], sources[j].Span.Slice(offset, count), target);
                }
            }
        }

        private byte[][] GetDecodeMatrix(IReadOnlyList<int> sourceIndexes)
        {
            char[] characters = new char[_DataShards];
            for (int i = 0; i < _DataShards; i++) characters[i] = (char)sourceIndexes[i];
            string key = new string(characters);

            if (_DecodeCache.TryGetValue(key, out byte[][]? cached)) return cached;

            byte[][] matrix = new byte[_DataShards][];
            for (int i = 0; i < _DataShards; i++) matrix[i] = (byte[])_Generator[sourceIndexes[i]].Clone();
            byte[][] inverse = CauchyMatrix.Invert(matrix);

            int capacity = _DecodeCacheCapacity;

            if (capacity > 0)
            {
                if (_DecodeCache.Count >= capacity) _DecodeCache.Clear();
                _DecodeCache[key] = inverse;
            }

            return inverse;
        }

        private void ReconstructFirst(byte[]?[] shards, int count)
        {
            ArgumentNullException.ThrowIfNull(shards);
            if (shards.Length != TotalShards)
                throw new ArgumentException("There must be " + TotalShards + " entries, but there are " + shards.Length + ".", nameof(shards));

            List<int> sourceIndexes = new List<int>();
            List<ReadOnlyMemory<byte>> sources = new List<ReadOnlyMemory<byte>>();
            List<int> targetIndexes = new List<int>();

            for (int i = 0; i < shards.Length; i++)
            {
                byte[]? shard = shards[i];

                if (shard != null)
                {
                    if (sources.Count > 0 && shard.Length != sources[0].Length)
                        throw new ArgumentException("Shard " + i + " differs in length from shard " + sourceIndexes[0] + ".", nameof(shards));
                    sourceIndexes.Add(i);
                    sources.Add(shard);
                }
                else if (i < count)
                {
                    targetIndexes.Add(i);
                }
            }

            if (sources.Count < _DataShards) throw new InsufficientShardsException(_DataShards, sources.Count);
            if (targetIndexes.Count == 0) return;

            byte[][] recovered = new byte[targetIndexes.Count][];
            Memory<byte>[] targets = new Memory<byte>[targetIndexes.Count];

            for (int i = 0; i < targets.Length; i++)
            {
                recovered[i] = new byte[sources[0].Length];
                targets[i] = recovered[i];
            }

            Recover(sourceIndexes, sources, targetIndexes, targets);
            for (int i = 0; i < targets.Length; i++) shards[targetIndexes[i]] = recovered[i];
        }

        private int CheckShards(IReadOnlyList<byte[]> shards)
        {
            ArgumentNullException.ThrowIfNull(shards);
            if (shards.Count != TotalShards)
                throw new ArgumentException("There must be " + TotalShards + " shards, but there are " + shards.Count + ".", nameof(shards));

            for (int i = 0; i < shards.Count; i++)
            {
                if (shards[i] == null) throw new ArgumentException("Shard " + i + " is missing.", nameof(shards));
                if (shards[i].Length != shards[0].Length) throw new ArgumentException("Shard " + i + " differs in length from shard 0.", nameof(shards));
            }

            return shards[0].Length;
        }

        private void CheckIndexes(IReadOnlyList<int> indexes, string name)
        {
            bool[] seen = new bool[TotalShards];

            for (int i = 0; i < indexes.Count; i++)
            {
                int index = indexes[i];
                if (index < 0 || index >= TotalShards)
                    throw new ArgumentException("Shard index " + index + " is not between 0 and " + (TotalShards - 1) + ".", name);
                if (seen[index]) throw new ArgumentException("Shard index " + index + " is in the list more than once.", name);
                seen[index] = true;
            }
        }

        private static int CheckBuffers(
            IReadOnlyList<ReadOnlyMemory<byte>> sources,
            string sourcesName,
            int sourceCount,
            IReadOnlyList<Memory<byte>> targets,
            string targetsName,
            int targetCount)
        {
            ArgumentNullException.ThrowIfNull(sources, sourcesName);
            ArgumentNullException.ThrowIfNull(targets, targetsName);
            if (sources.Count != sourceCount)
                throw new ArgumentException("There must be " + sourceCount + " buffers, but there are " + sources.Count + ".", sourcesName);
            if (targets.Count != targetCount)
                throw new ArgumentException("There must be " + targetCount + " buffers, but there are " + targets.Count + ".", targetsName);

            int length = sourceCount > 0 ? sources[0].Length : 0;

            for (int i = 0; i < sourceCount; i++)
            {
                if (sources[i].Length != length) throw new ArgumentException("Buffer " + i + " differs in length from buffer 0.", sourcesName);
            }

            for (int i = 0; i < targetCount; i++)
            {
                if (sourceCount > 0 && targets[i].Length != length)
                    throw new ArgumentException("Buffer " + i + " differs in length from the source buffers.", targetsName);
            }

            return length;
        }

        #endregion
    }
}
