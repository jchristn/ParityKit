namespace Test.Shared
{
    using System;

    using ParityKit;
    using Touchstone.Core;

    internal static class GaloisFieldSuite
    {
        private const string _Id = "GaloisField";

        internal static TestSuiteDescriptor Create()
        {
            return new TestSuiteDescriptor(_Id, "GF(2^8) arithmetic", new[]
            {
                ParityKitSuites.Case(_Id, "Multiply", "Every product matches shift-and-add multiplication", Multiply),
                ParityKitSuites.Case(_Id, "Divide", "Division undoes multiplication for every pair", Divide),
                ParityKitSuites.Case(_Id, "Exponential", "Powers of the generator repeat every 255, also for negative exponents", Exponential)
            });
        }

        private static void Multiply()
        {
            for (int a = 0; a < 256; a++)
            {
                for (int b = 0; b < 256; b++)
                    Check.True(GaloisField256.Multiply((byte)a, (byte)b) == Check.SlowMultiply(a, b), a + " times " + b);
            }

            Check.True(GaloisField256.Polynomial == 0x11D, "polynomial");
            Check.True(GaloisField256.Add(0x53, 0xCA) == 0x99, "addition");
        }

        private static void Divide()
        {
            for (int a = 0; a < 256; a++)
            {
                for (int b = 1; b < 256; b++)
                    Check.True(GaloisField256.Divide(GaloisField256.Multiply((byte)a, (byte)b), (byte)b) == a, a + " over " + b);
            }

            for (int a = 1; a < 256; a++)
                Check.True(GaloisField256.Multiply((byte)a, GaloisField256.Inverse((byte)a)) == 1, "inverse of " + a);

            Check.Throws<DivideByZeroException>(() => GaloisField256.Divide(5, 0), "division by 0");
            Check.Throws<DivideByZeroException>(() => GaloisField256.Inverse(0), "inverse of 0");
        }

        private static void Exponential()
        {
            byte value = 1;

            for (int i = 0; i < 600; i++)
            {
                Check.True(GaloisField256.Exponential(i) == value, "power " + i);
                Check.True(GaloisField256.Exponential(i - 765) == value, "power " + (i - 765));
                value = Check.SlowMultiply(value, 2);
            }
        }
    }
}
