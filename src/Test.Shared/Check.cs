namespace Test.Shared
{
    using System;

    internal static class Check
    {
        internal static void True(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        internal static void Same(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string message)
        {
            if (!expected.SequenceEqual(actual)) throw new InvalidOperationException(message + ": the bytes differ.");
        }

        internal static void Throws<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch (Exception e) when (e.GetType() == typeof(T))
            {
                return;
            }

            throw new InvalidOperationException(message + ": expected " + typeof(T).Name + ".");
        }

        internal static byte[] Bytes(Random random, int length)
        {
            byte[] result = new byte[length];
            random.NextBytes(result);
            return result;
        }

        // Multiplication by shifting and adding, written without the library's tables.
        internal static byte SlowMultiply(int left, int right)
        {
            int result = 0;

            for (int i = 0; i < 8; i++)
            {
                if ((right & (1 << i)) != 0) result ^= left << i;
            }

            for (int i = 15; i >= 8; i--)
            {
                if ((result & (1 << i)) != 0) result ^= 0x11D << (i - 8);
            }

            return (byte)result;
        }
    }
}
