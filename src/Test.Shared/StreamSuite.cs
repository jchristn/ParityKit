namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    using ParityKit;
    using Touchstone.Core;

    internal static class StreamSuite
    {
        private const string _Id = "Stream";

        internal static TestSuiteDescriptor Create()
        {
            return new TestSuiteDescriptor(_Id, "Stream coder", new[]
            {
                new TestCaseDescriptor(_Id, "Layout", "Shards have the documented layout for every length and chunk size", LayoutAsync),
                new TestCaseDescriptor(_Id, "RoundTrip", "Data and lost shards come back after random losses", RoundTripAsync),
                new TestCaseDescriptor(_Id, "Megabytes", "Several default-size stripes round trip", MegabytesAsync),
                new TestCaseDescriptor(_Id, "Failures", "Short, missing, and failing streams are reported", FailuresAsync),
                new TestCaseDescriptor(_Id, "Cancellation", "A canceled token stops every call", CancellationAsync)
            });
        }

        private static async Task LayoutAsync(CancellationToken token)
        {
            Random random = new Random(1);

            foreach (int k in new[] { 1, 2, 3, 5 })
            {
                foreach (int chunk in new[] { 1, 2, 7, 16 })
                {
                    ErasureCoder coder = new ErasureCoder(k, 2);
                    ErasureStreamCoder streams = new ErasureStreamCoder(coder, chunk);

                    for (int length = 0; length <= (k * chunk * 2) + 3; length++)
                    {
                        byte[] data = Check.Bytes(random, length);
                        MemoryStream[] expected = Outputs(k + 2);

                        for (int start = 0; start < length; start += k * chunk)
                        {
                            byte[][] stripe = coder.Split(data.AsSpan(start, Math.Min(k * chunk, length - start)));
                            for (int i = 0; i < stripe.Length; i++) expected[i].Write(stripe[i]);
                        }

                        byte[][] shards = await EncodeAsync(streams, data, token).ConfigureAwait(false);

                        for (int i = 0; i < shards.Length; i++)
                        {
                            string name = k + "+2, chunk " + chunk + ", length " + length + ", shard " + i;
                            Check.Same(expected[i].ToArray(), shards[i], name);
                            Check.True(streams.GetShardLength(length) == shards[i].Length, name + ": length");
                        }
                    }
                }
            }
        }

        private static async Task RoundTripAsync(CancellationToken token)
        {
            Random random = new Random(2);

            for (int round = 0; round < 300; round++)
            {
                ErasureCoder coder = new ErasureCoder(random.Next(1, 8), random.Next(1, 5));
                ErasureStreamCoder streams = new ErasureStreamCoder(coder, random.Next(1, 200));
                byte[] data = Check.Bytes(random, random.Next(0, 5000));
                byte[][] shards = await EncodeAsync(streams, data, token).ConfigureAwait(false);

                int[] order = Enumerable.Range(0, coder.TotalShards).ToArray();
                random.Shuffle(order);
                HashSet<int> lost = new HashSet<int>(order.Take(random.Next(0, coder.ParityShards + 1)));

                using (MemoryStream output = new MemoryStream())
                {
                    await streams.DecodeAsync(Inputs(shards, lost), output, data.Length, token).ConfigureAwait(false);
                    Check.Same(data, output.ToArray(), "data in round " + round);
                }

                MemoryStream?[] rebuilt = new MemoryStream?[shards.Length];
                foreach (int i in lost) rebuilt[i] = new MemoryStream();
                await streams.RebuildAsync(Inputs(shards, lost), rebuilt, data.Length, token).ConfigureAwait(false);
                foreach (int i in lost) Check.Same(shards[i], rebuilt[i]!.ToArray(), "shard " + i + " in round " + round);
            }
        }

        private static async Task MegabytesAsync(CancellationToken token)
        {
            ErasureStreamCoder streams = new ErasureStreamCoder(new ErasureCoder(4, 2));
            Check.True(streams.ChunkBytes == 1048576, "default chunk size");
            byte[] data = Check.Bytes(new Random(3), (9 * 1048576) + 12345);
            byte[][] shards = await EncodeAsync(streams, data, token).ConfigureAwait(false);

            using (MemoryStream output = new MemoryStream())
            {
                await streams.DecodeAsync(Inputs(shards, new HashSet<int> { 0, 2 }), output, data.Length, token).ConfigureAwait(false);
                Check.Same(data, output.ToArray(), "data");
            }
        }

        private static async Task FailuresAsync(CancellationToken token)
        {
            ErasureCoder coder = new ErasureCoder(3, 2);
            ErasureStreamCoder streams = new ErasureStreamCoder(coder, 10);
            byte[] data = Check.Bytes(new Random(4), 100);
            byte[][] shards = await EncodeAsync(streams, data, token).ConfigureAwait(false);

            Check.Throws<ArgumentNullException>(() => new ErasureStreamCoder(null!), "null coder");
            Check.Throws<ArgumentOutOfRangeException>(() => new ErasureStreamCoder(coder, 0), "chunk of 0");
            Check.Throws<ArgumentOutOfRangeException>(() => new ErasureStreamCoder(coder, 64 * 1024 * 1024 + 1), "chunk above the maximum");

            await ThrowsAsync<InsufficientShardsException>(() => streams.DecodeAsync(Inputs(shards, new HashSet<int> { 0, 1, 2 }), Stream.Null, 100, token), "3 lost shards").ConfigureAwait(false);
            await ThrowsAsync<ArgumentException>(() => streams.DecodeAsync(new Stream?[4], Stream.Null, 100, token), "4 streams").ConfigureAwait(false);
            await ThrowsAsync<ArgumentOutOfRangeException>(() => streams.DecodeAsync(Inputs(shards, new HashSet<int>()), Stream.Null, -1, token), "negative length").ConfigureAwait(false);
            await ThrowsAsync<ArgumentException>(() => streams.RebuildAsync(Inputs(shards, new HashSet<int>()), Outputs(5), 100, token), "input and output").ConfigureAwait(false);
            await ThrowsAsync<ArgumentException>(() => streams.EncodeAsync(new MemoryStream(data), new Stream[] { Stream.Null, Stream.Null, null!, Stream.Null, Stream.Null }, token), "null output").ConfigureAwait(false);

            byte[][] cut = shards.Select(s => (byte[])s.Clone()).ToArray();
            cut[1] = cut[1].AsSpan(0, cut[1].Length - 1).ToArray();
            await ThrowsAsync<EndOfStreamException>(() => streams.DecodeAsync(Inputs(cut, new HashSet<int>()), Stream.Null, 100, token), "short shard").ConfigureAwait(false);

            Stream[] outputs = Outputs(5);
            outputs[3] = new MemoryStream(new byte[5], true);
            await ThrowsAsync<NotSupportedException>(() => streams.EncodeAsync(new MemoryStream(data), outputs, token), "full output").ConfigureAwait(false);
        }

        private static async Task CancellationAsync(CancellationToken token)
        {
            ErasureStreamCoder streams = new ErasureStreamCoder(new ErasureCoder(2, 1), 10);
            byte[] data = new byte[100];
            byte[][] shards = await EncodeAsync(streams, data, token).ConfigureAwait(false);
            CancellationToken canceled = new CancellationToken(true);
            Stream?[] inputs = Inputs(shards, new HashSet<int> { 0 });

            await ThrowsAsync<OperationCanceledException>(() => streams.EncodeAsync(new MemoryStream(data), Outputs(3), canceled), "encode").ConfigureAwait(false);
            await ThrowsAsync<OperationCanceledException>(() => streams.DecodeAsync(inputs, Stream.Null, 100, canceled), "decode").ConfigureAwait(false);
            await ThrowsAsync<OperationCanceledException>(() => streams.RebuildAsync(inputs, new Stream?[] { Stream.Null, null, null }, 100, canceled), "rebuild").ConfigureAwait(false);
        }

        private static async Task<byte[][]> EncodeAsync(ErasureStreamCoder streams, byte[] data, CancellationToken token)
        {
            MemoryStream[] outputs = Outputs(streams.Coder.TotalShards);

            using (TrickleStream input = new TrickleStream(data))
            {
                long length = await streams.EncodeAsync(input, outputs, token).ConfigureAwait(false);
                Check.True(length == data.Length, "returned length");
            }

            return outputs.Select(o => o.ToArray()).ToArray();
        }

        private static MemoryStream[] Outputs(int count)
        {
            return Enumerable.Range(0, count).Select(i => new MemoryStream()).ToArray();
        }

        private static Stream?[] Inputs(byte[][] shards, HashSet<int> lost)
        {
            return shards.Select((s, i) => lost.Contains(i) ? null : (Stream)new TrickleStream(s)).ToArray();
        }

        private static async Task ThrowsAsync<T>(Func<Task> action, string message) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (T)
            {
                return;
            }

            throw new InvalidOperationException(message + ": expected " + typeof(T).Name + ".");
        }
    }
}
