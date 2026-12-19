namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;

    using ParityKit;
    using Touchstone.Core;

    internal static class ErasureCoderSuite
    {
        private const string _Id = "ErasureCoder";

        internal static TestSuiteDescriptor Create()
        {
            return new TestSuiteDescriptor(_Id, "Erasure coder", new[]
            {
                ParityKitSuites.Case(_Id, "IsaLVectors", "Parity matches Intel ISA-L for ten shapes", IsaLVectors),
                ParityKitSuites.Case(_Id, "IsaLBytes", "Parity bytes match Intel ISA-L for 4+2", IsaLBytes),
                ParityKitSuites.Case(_Id, "Lengths", "Every length from 0 to 130 and odd buffer offsets match plain arithmetic", Lengths),
                ParityKitSuites.Case(_Id, "EveryPattern", "Every loss pattern of 2+1 to 16+4 is recovered", EveryPattern),
                ParityKitSuites.Case(_Id, "LargeShapes", "Random losses in shapes of up to 256 shards are recovered", LargeShapes),
                ParityKitSuites.Case(_Id, "ReconstructData", "ReconstructData leaves missing parity null", ReconstructData),
                ParityKitSuites.Case(_Id, "RecoverRange", "Recover computes a byte range from shards in any order", RecoverRange),
                ParityKitSuites.Case(_Id, "SplitJoin", "Split and Join return the data for every length", SplitJoin),
                ParityKitSuites.Case(_Id, "Verify", "Verify finds one changed bit in any shard", Verify),
                ParityKitSuites.Case(_Id, "DecodeCache", "Results do not depend on the decode cache", DecodeCache),
                ParityKitSuites.Case(_Id, "Concurrent", "One instance serves many threads", Concurrent),
                ParityKitSuites.Case(_Id, "Arguments", "Wrong arguments are refused and change nothing", Arguments)
            });
        }

        // The expected values come from ec_encode_data_base and gf_gen_cauchy1_matrix of ISA-L 2.31.1.
        private static void IsaLVectors()
        {
            Vector(2, 1, 16, 0x00e86dce235fd0daUL);
            Vector(4, 2, 16, 0x2488e0d6ba223ba9UL);
            Vector(6, 3, 16, 0xa50bd8a389e96c01UL);
            Vector(10, 4, 1000, 0x462072ddf6660fafUL);
            Vector(16, 4, 4099, 0x309608d82e627d2dUL);
            Vector(17, 3, 777, 0xfbbe513ff9f7c99cUL);
            Vector(128, 128, 100, 0x485c5c26dc0956c1UL);
            Vector(200, 56, 333, 0x8caa8119d60e9610UL);
            Vector(255, 1, 64, 0x9cd135035501babaUL);
            Vector(1, 255, 50, 0x9fbe2180b7abf5e5UL);
        }

        private static void Vector(int dataShards, int parityShards, int length, ulong expected)
        {
            byte[][] shards = Pattern(dataShards, parityShards, length);
            new ErasureCoder(dataShards, parityShards).Encode(shards);
            ulong hash = 14695981039346656037UL;

            for (int i = dataShards; i < shards.Length; i++)
            {
                foreach (byte value in shards[i]) hash = unchecked((hash ^ value) * 1099511628211UL);
            }

            Check.True(hash == expected, dataShards + "+" + parityShards + " differs from ISA-L");
        }

        private static void IsaLBytes()
        {
            byte[][] shards = Pattern(4, 2, 16);
            new ErasureCoder(4, 2).Encode(shards);
            Check.Same(Convert.FromHexString("fb91a23b318d4981b580a3d12067e263"), shards[4], "parity 0");
            Check.Same(Convert.FromHexString("17c89cb15c876a45c92ec85b4d6d321e"), shards[5], "parity 1");
        }

        private static byte[][] Pattern(int dataShards, int parityShards, int length)
        {
            byte[][] shards = new byte[dataShards + parityShards][];

            for (int i = 0; i < shards.Length; i++)
            {
                shards[i] = new byte[length];
                if (i >= dataShards) continue;
                for (int j = 0; j < length; j++) shards[i][j] = (byte)((i * 131) + (j * 31) + ((j >> 8) * 17) + 7);
            }

            return shards;
        }

        private static void Lengths()
        {
            Random random = new Random(1);
            ErasureCoder coder = new ErasureCoder(3, 2);

            for (int length = 0; length <= 130; length++)
            {
                byte[][] buffers = new byte[5][];
                ReadOnlyMemory<byte>[] data = new ReadOnlyMemory<byte>[3];
                Memory<byte>[] parity = new Memory<byte>[2];

                for (int i = 0; i < 5; i++)
                {
                    buffers[i] = Check.Bytes(random, length + 12);
                    if (i < 3) data[i] = buffers[i].AsMemory(i + 1, length);
                    else parity[i - 3] = buffers[i].AsMemory(i + 1, length);
                }

                byte[][] before = buffers.Select(b => (byte[])b.Clone()).ToArray();
                coder.Encode(data, parity);

                for (int p = 0; p < 2; p++)
                {
                    byte[] expected = before[3 + p];

                    for (int i = 0; i < length; i++)
                    {
                        byte sum = 0;
                        for (int d = 0; d < 3; d++) sum ^= Check.SlowMultiply(GaloisField256.Inverse((byte)((3 + p) ^ d)), data[d].Span[i]);
                        expected[4 + p + i] = sum;
                    }

                    Check.Same(expected, buffers[3 + p], "length " + length + ", including the bytes around the buffer");
                }

                for (int d = 0; d < 3; d++) Check.Same(before[d], buffers[d], "data must not change");
            }
        }

        private static void EveryPattern()
        {
            Random random = new Random(2);

            for (int k = 2; k <= 16; k++)
            {
                for (int m = 1; m <= 4; m++)
                {
                    ErasureCoder coder = new ErasureCoder(k, m);
                    byte[][] original = coder.Split(Check.Bytes(random, k * 19));

                    for (int lost = 1; lost < 1 << (k + m); lost++)
                    {
                        if (System.Numerics.BitOperations.PopCount((uint)lost) > m) continue;
                        byte[]?[] shards = new byte[]?[k + m];
                        for (int i = 0; i < shards.Length; i++) shards[i] = (lost & (1 << i)) == 0 ? original[i] : null;
                        coder.Reconstruct(shards);
                        for (int i = 0; i < shards.Length; i++) Check.Same(original[i], shards[i], k + "+" + m + " pattern " + lost + " shard " + i);
                    }
                }
            }
        }

        private static void LargeShapes()
        {
            Random random = new Random(3);
            int[] dataShards = new[] { 1, 1, 128, 200, 255, 50 };
            int[] parityShards = new[] { 1, 255, 128, 56, 1, 20 };

            for (int shape = 0; shape < dataShards.Length; shape++)
            {
                ErasureCoder coder = new ErasureCoder(dataShards[shape], parityShards[shape]);
                byte[][] original = coder.Split(Check.Bytes(random, (dataShards[shape] * 40) - 3));

                for (int round = 0; round < 20; round++)
                {
                    byte[]?[] shards = original.ToArray();
                    int[] order = Shuffle(random, shards.Length);
                    for (int i = 0; i < coder.ParityShards; i++) shards[order[i]] = null;
                    coder.Reconstruct(shards);
                    for (int i = 0; i < shards.Length; i++) Check.Same(original[i], shards[i], "shape " + shape + " shard " + i);
                }
            }
        }

        private static void ReconstructData()
        {
            ErasureCoder coder = new ErasureCoder(4, 3);
            byte[][] original = coder.Split(Check.Bytes(new Random(4), 100));
            byte[]?[] shards = original.ToArray();
            shards[1] = null;
            shards[3] = null;
            shards[5] = null;
            coder.ReconstructData(shards);
            for (int i = 0; i < 4; i++) Check.Same(original[i], shards[i], "shard " + i);
            Check.True(shards[5] == null, "missing parity must stay null");
            Check.True(ReferenceEquals(original[0], shards[0]), "present shards must not be replaced");
        }

        private static void RecoverRange()
        {
            Random random = new Random(5);
            ErasureCoder coder = new ErasureCoder(6, 3);
            byte[][] original = coder.Split(Check.Bytes(random, 6 * 50000));

            for (int round = 0; round < 200; round++)
            {
                int[] order = Shuffle(random, 9);
                int offset = random.Next(49000);
                int length = random.Next(1, 50000 - offset);
                int[] sourceIndexes = order.Take(6 + random.Next(3)).ToArray();
                int[] targetIndexes = Shuffle(random, 9).Take(random.Next(1, 10)).ToArray();
                ReadOnlyMemory<byte>[] sources = sourceIndexes.Select(i => (ReadOnlyMemory<byte>)original[i].AsMemory(offset, length)).ToArray();
                Memory<byte>[] targets = targetIndexes.Select(i => new Memory<byte>(Check.Bytes(random, length))).ToArray();
                coder.Recover(sourceIndexes, sources, targetIndexes, targets);
                for (int i = 0; i < targets.Length; i++)
                    Check.Same(original[targetIndexes[i]].AsSpan(offset, length), targets[i].Span, "round " + round);
            }
        }

        private static void SplitJoin()
        {
            Random random = new Random(6);
            ErasureCoder coder = new ErasureCoder(5, 2);

            for (int length = 0; length < 100; length++)
            {
                byte[] data = Check.Bytes(random, length);
                byte[][] shards = coder.Split(data);
                Check.True(shards.Length == 7 && shards.All(s => s.Length == (length + 4) / 5), "shard length for " + length);
                Check.Same(data, coder.Join(shards, length), "length " + length);
                Check.True(coder.Verify(shards), "verify " + length);
            }

            Check.True(coder.GetShardLength(Int64.MaxValue) == (Int64.MaxValue / 5) + 1, "no overflow");
        }

        private static void Verify()
        {
            ErasureCoder coder = new ErasureCoder(4, 2);
            byte[][] shards = coder.Split(Check.Bytes(new Random(7), 4 * 40000));
            Check.True(coder.Verify(shards), "intact");

            foreach (int position in new[] { 0, 16383, 16384, 39999 })
            {
                for (int i = 0; i < 6; i++)
                {
                    shards[i][position] ^= 0x10;
                    Check.True(!coder.Verify(shards), "shard " + i + " position " + position);
                    shards[i][position] ^= 0x10;
                }
            }
        }

        private static void DecodeCache()
        {
            Random random = new Random(8);

            foreach (int capacity in new[] { -5, 0, 1, 3, 1000000 })
            {
                ErasureCoder coder = new ErasureCoder(5, 3) { DecodeCacheCapacity = capacity };
                Check.True(coder.DecodeCacheCapacity == Math.Clamp(capacity, 0, 65536), "clamping");
                byte[][] original = coder.Split(Check.Bytes(random, 200));

                for (int round = 0; round < 200; round++)
                {
                    byte[]?[] shards = original.ToArray();
                    foreach (int i in Shuffle(random, 8).Take(3)) shards[i] = null;
                    coder.Reconstruct(shards);
                    for (int i = 0; i < 8; i++) Check.Same(original[i], shards[i], "capacity " + capacity);
                }
            }
        }

        private static void Concurrent()
        {
            ErasureCoder coder = new ErasureCoder(6, 3) { DecodeCacheCapacity = 4 };

            Parallel.For(0, 64, worker =>
            {
                Random random = new Random(worker);
                byte[] data = Check.Bytes(random, 5000);

                for (int round = 0; round < 50; round++)
                {
                    byte[]?[] shards = coder.Split(data);
                    foreach (int i in Shuffle(random, 9).Take(3)) shards[i] = null;
                    coder.ReconstructData(shards);
                    Check.Same(data, coder.Join(shards!, data.Length), "worker " + worker);
                }
            });
        }

        private static void Arguments()
        {
            Check.Throws<ArgumentOutOfRangeException>(() => new ErasureCoder(0, 1), "0 data shards");
            Check.Throws<ArgumentOutOfRangeException>(() => new ErasureCoder(1, 0), "0 parity shards");
            Check.Throws<ArgumentOutOfRangeException>(() => new ErasureCoder(200, 57), "257 shards");
            Check.Throws<ArgumentOutOfRangeException>(() => new ErasureCoder(Int32.MaxValue, 1), "too many data shards");
            Check.Throws<ArgumentOutOfRangeException>(() => new ErasureCoder(1, Int32.MaxValue), "too many parity shards");

            ErasureCoder coder = new ErasureCoder(3, 2);
            Check.True(coder.DataShards == 3 && coder.ParityShards == 2 && coder.TotalShards == 5, "shape");
            byte[][] good = coder.Split(new byte[30]);

            Check.Throws<ArgumentNullException>(() => coder.Encode(null!), "null shards");
            Check.Throws<ArgumentNullException>(() => coder.Reconstruct(null!), "null shards");
            Check.Throws<ArgumentException>(() => coder.Encode(good.Take(4).ToArray()), "4 of 5 shards");
            Check.Throws<ArgumentException>(() => coder.Encode(new byte[][] { good[0], good[1], null!, good[3], good[4] }), "a missing shard");
            Check.Throws<ArgumentException>(() => coder.Encode(new byte[][] { good[0], new byte[9], good[2], good[3], good[4] }), "unequal shards");
            Check.Throws<ArgumentException>(() => coder.Reconstruct(new byte[]?[] { good[0], new byte[9], good[2], null, good[4] }), "unequal shards");
            Check.Throws<ArgumentException>(() => coder.Join(new byte[][] { good[0], null!, good[2] }, 30), "join without a data shard");
            Check.Throws<ArgumentOutOfRangeException>(() => coder.Join(good, 31), "join of too much");
            Check.Throws<ArgumentOutOfRangeException>(() => coder.Join(good, -1), "join of a negative length");
            Check.Throws<ArgumentOutOfRangeException>(() => coder.GetShardLength(-1), "negative length");

            byte[]?[] tooFew = new byte[]?[] { good[0], null, null, null, good[4] };
            Check.Throws<InsufficientShardsException>(() => coder.Reconstruct(tooFew), "2 of 5 shards");
            Check.True(tooFew.Count(s => s == null) == 3, "a failed call must not fill in shards");

            ReadOnlyMemory<byte>[] sources = new ReadOnlyMemory<byte>[] { good[0], good[1], good[2] };
            Memory<byte>[] targets = new Memory<byte>[] { new byte[10] };
            Check.Throws<ArgumentException>(() => coder.Recover(new[] { 0, 1, 1 }, sources, new[] { 3 }, targets), "repeated source");
            Check.Throws<ArgumentException>(() => coder.Recover(new[] { 0, 1, 5 }, sources, new[] { 3 }, targets), "source out of range");
            Check.Throws<ArgumentException>(() => coder.Recover(new[] { 0, 1, 2 }, sources, new[] { -1 }, targets), "target out of range");
            Check.Throws<ArgumentException>(() => coder.Recover(new[] { 0, 1 }, sources, new[] { 3 }, targets), "lists of unequal length");
            Check.Throws<ArgumentException>(() => coder.Recover(new[] { 0, 1, 2 }, sources, new[] { 3 }, new Memory<byte>[] { new byte[9] }), "short target");
            Check.Throws<InsufficientShardsException>(() => coder.Recover(new[] { 0, 1 }, sources.Take(2).ToArray(), new[] { 3 }, targets), "too few sources");
        }

        private static int[] Shuffle(Random random, int count)
        {
            int[] result = Enumerable.Range(0, count).ToArray();
            random.Shuffle(result);
            return result;
        }
    }
}
