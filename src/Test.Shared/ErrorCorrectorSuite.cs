namespace Test.Shared
{
    using System;
    using System.Linq;
    using System.Text;

    using ParityKit;
    using Touchstone.Core;

    internal static class ErrorCorrectorSuite
    {
        private const string _Id = "ErrorCorrector";

        internal static TestSuiteDescriptor Create()
        {
            return new TestSuiteDescriptor(_Id, "Error corrector", new[]
            {
                ParityKitSuites.Case(_Id, "Vectors", "Parity matches a QR code and the Python package reedsolo", Vectors),
                ParityKitSuites.Case(_Id, "EverySingleError", "Every possible damage to one byte is corrected", EverySingleError),
                ParityKitSuites.Case(_Id, "ErrorsAndErasures", "Every mix of errors and erasures up to the limit is corrected", ErrorsAndErasures),
                ParityKitSuites.Case(_Id, "TooMuchDamage", "Too much damage never returns an invalid codeword or changes the input", TooMuchDamage),
                ParityKitSuites.Case(_Id, "Arguments", "Wrong arguments are refused", Arguments)
            });
        }

        private static void Vectors()
        {
            Vector(Convert.FromHexString("40d2754776173206272696c6c69670ec"), "bc2a90136bafeffd4be0");
            Vector(Enumerable.Range(0, 223).Select(i => (byte)((i * 131) + 7)).ToArray(), "f76abd25e2295a8fa3ca103a66f8fd9cf745a37a4a215cc9f762d13d5ead825e");
            Vector(Encoding.ASCII.GetBytes("ParityKit"), "f594906e6212a937");
        }

        private static void Vector(byte[] message, string parity)
        {
            byte[] expected = Convert.FromHexString(parity);
            byte[] codeword = new ErrorCorrector(expected.Length).Encode(message);
            Check.Same(message, codeword.AsSpan(0, message.Length), "message");
            Check.Same(expected, codeword.AsSpan(message.Length), "parity");
        }

        private static void EverySingleError()
        {
            ErrorCorrector corrector = new ErrorCorrector(2);
            byte[] original = corrector.Encode(Check.Bytes(new Random(1), 20));

            for (int position = 0; position < original.Length; position++)
            {
                for (int change = 1; change < 256; change++)
                {
                    byte[] codeword = (byte[])original.Clone();
                    codeword[position] ^= (byte)change;
                    Check.True(corrector.Decode(codeword) == 1, "one correction");
                    Check.Same(original, codeword, "position " + position + " change " + change);
                }
            }
        }

        private static void ErrorsAndErasures()
        {
            Random random = new Random(2);

            foreach (int parity in new[] { 1, 2, 3, 8, 16, 32, 101, 254 })
            {
                ErrorCorrector corrector = new ErrorCorrector(parity);
                Check.True(corrector.MaximumMessageLength == 255 - parity && corrector.ParityBytes == parity, "limits");

                for (int erased = 0; erased <= parity; erased++)
                {
                    foreach (int messageLength in new[] { 1, corrector.MaximumMessageLength, random.Next(1, corrector.MaximumMessageLength + 1) })
                    {
                        byte[] original = corrector.Encode(Check.Bytes(random, messageLength));
                        byte[] codeword = (byte[])original.Clone();
                        int errors = (parity - erased) / 2;
                        int[] positions = Enumerable.Range(0, codeword.Length).ToArray();
                        random.Shuffle(positions);

                        // Every other erasure is a false alarm: the byte is listed, but not damaged.
                        for (int i = 0; i < erased + errors; i++)
                        {
                            if (i >= erased || i % 2 == 0) codeword[positions[i]] ^= (byte)random.Next(1, 256);
                        }

                        int corrected = corrector.Decode(codeword, positions.AsSpan(0, erased));
                        Check.Same(original, codeword, parity + " parity, " + erased + " erased, " + errors + " errors");
                        Check.True(corrected == ((erased + 1) / 2) + errors, "number of corrections");
                    }
                }
            }
        }

        private static void TooMuchDamage()
        {
            Random random = new Random(3);
            ErrorCorrector corrector = new ErrorCorrector(8);
            int refused = 0;

            for (int round = 0; round < 5000; round++)
            {
                byte[] codeword = corrector.Encode(Check.Bytes(random, 60));
                for (int i = 0; i < 5 + random.Next(20); i++) codeword[random.Next(68)] ^= (byte)random.Next(1, 256);
                byte[] before = (byte[])codeword.Clone();

                if (corrector.TryDecode(codeword, out int corrected))
                {
                    byte[] check = corrector.Encode(codeword.AsSpan(0, 60));
                    Check.Same(check, codeword, "an accepted codeword must be valid");
                    Check.True(corrected <= 4, "corrections beyond the limit");
                }
                else
                {
                    refused++;
                    Check.Same(before, codeword, "a refused codeword must not change");
                    Check.True(corrected == 0, "no corrections");
                }
            }

            Check.True(refused > 4500, "only " + refused + " of 5000 were refused");
            byte[] noise = Enumerable.Range(0, 68).Select(i => (byte)(i * i)).ToArray();
            Check.Throws<UncorrectableDataException>(() => corrector.Decode(noise), "noise");
            Check.True(!corrector.TryDecode(noise, out int none, Enumerable.Range(0, 9).ToArray()), "9 erasures with 8 parity bytes");
        }

        private static void Arguments()
        {
            Check.Throws<ArgumentOutOfRangeException>(() => new ErrorCorrector(0), "0 parity bytes");
            Check.Throws<ArgumentOutOfRangeException>(() => new ErrorCorrector(255), "255 parity bytes");
            ErrorCorrector corrector = new ErrorCorrector(10);
            Check.Throws<ArgumentException>(() => corrector.Encode(Array.Empty<byte>()), "empty message");
            Check.Throws<ArgumentException>(() => corrector.Encode(new byte[246]), "long message");
            Check.Throws<ArgumentException>(() => corrector.Encode(new byte[5], new byte[9]), "short parity");
            Check.Throws<ArgumentException>(() => corrector.Decode(new byte[10]), "codeword without a message");
            Check.Throws<ArgumentException>(() => corrector.Decode(new byte[256]), "long codeword");
            Check.Throws<ArgumentException>(() => corrector.Decode(new byte[20], new[] { 20 }), "position out of range");
            Check.Throws<ArgumentException>(() => corrector.Decode(new byte[20], new[] { 3, 3 }), "repeated position");
        }
    }
}
