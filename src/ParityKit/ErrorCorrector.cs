namespace ParityKit
{
    using System;

    /// <summary>
    /// Reed-Solomon forward error correction for short messages. It finds and corrects damaged bytes at unknown positions, which
    /// <see cref="ErasureCoder"/> cannot do.
    /// </summary>
    /// <remarks>
    /// A codeword is the message followed by the parity bytes, 255 bytes at most. With p parity bytes, a codeword with e damaged
    /// bytes at unknown positions and s damaged bytes at known positions is corrected when 2e + s is at most p.
    /// The code has the polynomial 0x11D, the generator 2, and 0 as the first consecutive root.
    /// Instances are thread-safe.
    /// </remarks>
    public class ErrorCorrector
    {
        #region Public-Members

        /// <summary>
        /// The largest codeword in bytes, message and parity together: 255.
        /// </summary>
        public static int MaximumCodewordLength
        {
            get { return _MaximumCodewordLength; }
        }

        /// <summary>
        /// The number of parity bytes in each codeword.
        /// </summary>
        public int ParityBytes
        {
            get { return _ParityBytes; }
        }

        /// <summary>
        /// The longest message in bytes.
        /// </summary>
        public int MaximumMessageLength
        {
            get { return _MaximumCodewordLength - _ParityBytes; }
        }

        #endregion

        #region Private-Members

        private const int _MaximumCodewordLength = 255;
        private readonly int _ParityBytes;
        private readonly byte[] _Generator;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="parityBytes">The number of parity bytes in each codeword. Minimum 1, maximum 254. Half as many damaged
        /// bytes, rounded down, can be corrected at unknown positions.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when the number is out of range.</exception>
        public ErrorCorrector(int parityBytes)
        {
            if (parityBytes < 1 || parityBytes > _MaximumCodewordLength - 1)
                throw new ArgumentOutOfRangeException(nameof(parityBytes), parityBytes, "There must be 1 to 254 parity bytes.");

            _ParityBytes = parityBytes;
            _Generator = BuildGenerator(parityBytes);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute the parity bytes of a message.
        /// </summary>
        /// <param name="message">The message, 1 to <see cref="MaximumMessageLength"/> bytes.</param>
        /// <param name="parity">Receives the parity bytes. Must be exactly <see cref="ParityBytes"/> long and must not overlap the
        /// message.</param>
        /// <exception cref="ArgumentException">Thrown when the message or the parity has the wrong length.</exception>
        public void Encode(ReadOnlySpan<byte> message, Span<byte> parity)
        {
            if (message.Length < 1 || message.Length > MaximumMessageLength)
                throw new ArgumentException("The message must be 1 to " + MaximumMessageLength + " bytes long, but has " + message.Length + ".", nameof(message));
            if (parity.Length != _ParityBytes)
                throw new ArgumentException("The parity must be " + _ParityBytes + " bytes long, but has " + parity.Length + ".", nameof(parity));

            parity.Clear();

            for (int i = 0; i < message.Length; i++)
            {
                byte feedback = (byte)(message[i] ^ parity[0]);
                parity.Slice(1).CopyTo(parity);
                parity[_ParityBytes - 1] = 0;
                if (feedback == 0) continue;
                for (int j = 0; j < _ParityBytes; j++) parity[j] ^= GaloisField256.Multiply(feedback, _Generator[j + 1]);
            }
        }

        /// <summary>
        /// Create a codeword: the message followed by its parity bytes.
        /// </summary>
        /// <param name="message">The message, 1 to <see cref="MaximumMessageLength"/> bytes.</param>
        /// <returns>The codeword.</returns>
        /// <exception cref="ArgumentException">Thrown when the message has the wrong length.</exception>
        public byte[] Encode(ReadOnlySpan<byte> message)
        {
            if (message.Length < 1 || message.Length > MaximumMessageLength)
                throw new ArgumentException("The message must be 1 to " + MaximumMessageLength + " bytes long, but has " + message.Length + ".", nameof(message));

            byte[] codeword = new byte[message.Length + _ParityBytes];
            message.CopyTo(codeword);
            Encode(message, codeword.AsSpan(message.Length));
            return codeword;
        }

        /// <summary>
        /// Correct a codeword in place.
        /// </summary>
        /// <param name="codeword">The message followed by its parity bytes. It is left unchanged when it cannot be
        /// corrected.</param>
        /// <param name="erasures">The positions of bytes that are known to be damaged, if any, without repeats. Each costs half as
        /// much parity as damage at an unknown position.</param>
        /// <returns>The number of bytes that were changed.</returns>
        /// <exception cref="ArgumentException">Thrown when the codeword has the wrong length, or a position is out of range or
        /// repeated.</exception>
        /// <exception cref="UncorrectableDataException">Thrown when there is too much damage. Very heavy damage can, rarely, look
        /// like a different valid codeword, so keep a checksum of the message where that matters.</exception>
        public int Decode(Span<byte> codeword, ReadOnlySpan<int> erasures = default)
        {
            if (!TryDecode(codeword, out int corrected, erasures))
                throw new UncorrectableDataException("The codeword has more damage than " + _ParityBytes + " parity bytes can correct.");
            return corrected;
        }

        /// <summary>
        /// Correct a codeword in place, without an exception when there is too much damage.
        /// </summary>
        /// <param name="codeword">The message followed by its parity bytes. It is left unchanged when it cannot be
        /// corrected.</param>
        /// <param name="corrected">Receives the number of bytes that were changed.</param>
        /// <param name="erasures">The positions of bytes that are known to be damaged, if any, without repeats.</param>
        /// <returns>True if the codeword is now valid, false if there is too much damage.</returns>
        /// <exception cref="ArgumentException">Thrown when the codeword has the wrong length, or a position is out of range or
        /// repeated.</exception>
        public bool TryDecode(Span<byte> codeword, out int corrected, ReadOnlySpan<int> erasures = default)
        {
            corrected = 0;
            CheckCodeword(codeword, erasures);

            byte[] syndromes = new byte[_ParityBytes];
            if (ComputeSyndromes(codeword, syndromes)) return true;
            if (erasures.Length > _ParityBytes) return false;

            byte[] locator = BuildLocator(syndromes, codeword.Length, erasures);
            int degree = _ParityBytes;
            while (degree > 0 && locator[degree] == 0) degree--;
            if (degree == 0 || (2 * degree) - erasures.Length > _ParityBytes) return false;

            int[] positions = new int[degree];
            int found = 0;

            for (int i = 0; i < codeword.Length && found < degree; i++)
            {
                if (Evaluate(locator, degree, GaloisField256.Exponential(i + 1 - codeword.Length)) == 0) positions[found++] = i;
            }

            if (found != degree) return false;

            byte[] evaluator = new byte[degree];

            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j <= i; j++) evaluator[i] ^= GaloisField256.Multiply(syndromes[i - j], locator[j]);
            }

            byte[] magnitudes = new byte[degree];

            for (int i = 0; i < degree; i++)
            {
                byte location = GaloisField256.Exponential(codeword.Length - 1 - positions[i]);
                byte inverse = GaloisField256.Inverse(location);
                byte derivative = 0;
                byte power = 1;
                byte square = GaloisField256.Multiply(inverse, inverse);

                for (int j = 1; j <= degree; j += 2)
                {
                    derivative ^= GaloisField256.Multiply(locator[j], power);
                    power = GaloisField256.Multiply(power, square);
                }

                if (derivative == 0) return false;
                byte numerator = GaloisField256.Multiply(location, Evaluate(evaluator, degree - 1, inverse));
                magnitudes[i] = GaloisField256.Divide(numerator, derivative);
            }

            Apply(codeword, positions, magnitudes);

            if (!ComputeSyndromes(codeword, syndromes))
            {
                Apply(codeword, positions, magnitudes);
                return false;
            }

            for (int i = 0; i < degree; i++)
            {
                if (magnitudes[i] != 0) corrected++;
            }

            return true;
        }

        #endregion

        #region Private-Methods

        private static byte[] BuildGenerator(int parityBytes)
        {
            // The product of (x - 2^i), highest power first.
            byte[] generator = new byte[parityBytes + 1];
            generator[0] = 1;

            for (int i = 0; i < parityBytes; i++)
            {
                byte root = GaloisField256.Exponential(i);
                for (int j = i + 1; j > 0; j--) generator[j] ^= GaloisField256.Multiply(generator[j - 1], root);
            }

            return generator;
        }

        private static byte Evaluate(byte[] polynomial, int degree, byte value)
        {
            byte result = 0;
            for (int i = degree; i >= 0; i--) result = (byte)(GaloisField256.Multiply(result, value) ^ polynomial[i]);
            return result;
        }

        private static bool ComputeSyndromes(ReadOnlySpan<byte> codeword, byte[] syndromes)
        {
            bool valid = true;

            for (int i = 0; i < syndromes.Length; i++)
            {
                byte root = GaloisField256.Exponential(i);
                byte sum = 0;
                for (int j = 0; j < codeword.Length; j++) sum = (byte)(GaloisField256.Multiply(sum, root) ^ codeword[j]);
                syndromes[i] = sum;
                if (sum != 0) valid = false;
            }

            return valid;
        }

        private static void Apply(Span<byte> codeword, int[] positions, byte[] magnitudes)
        {
            for (int i = 0; i < positions.Length; i++) codeword[positions[i]] ^= magnitudes[i];
        }

        // Berlekamp-Massey, started from the known positions. The result has the inverse location of each damaged byte as a root,
        // lowest power first.
        private byte[] BuildLocator(byte[] syndromes, int codewordLength, ReadOnlySpan<int> erasures)
        {
            byte[] locator = new byte[_ParityBytes + 1];
            locator[0] = 1;

            for (int i = 0; i < erasures.Length; i++)
            {
                byte location = GaloisField256.Exponential(codewordLength - 1 - erasures[i]);
                for (int j = i + 1; j > 0; j--) locator[j] ^= GaloisField256.Multiply(locator[j - 1], location);
            }

            byte[] previous = (byte[])locator.Clone();
            int errors = erasures.Length;

            for (int step = erasures.Length + 1; step <= _ParityBytes; step++)
            {
                byte discrepancy = 0;
                for (int i = 0; i < step; i++) discrepancy ^= GaloisField256.Multiply(locator[i], syndromes[step - i - 1]);

                byte[] shifted = new byte[_ParityBytes + 1];
                Array.Copy(previous, 0, shifted, 1, _ParityBytes);

                if (discrepancy == 0)
                {
                    previous = shifted;
                    continue;
                }

                byte[] next = (byte[])locator.Clone();
                for (int i = 1; i <= _ParityBytes; i++) next[i] ^= GaloisField256.Multiply(discrepancy, shifted[i]);

                if (2 * errors <= step + erasures.Length - 1)
                {
                    errors = step + erasures.Length - errors;
                    for (int i = 0; i <= _ParityBytes; i++) previous[i] = GaloisField256.Divide(locator[i], discrepancy);
                }
                else
                {
                    previous = shifted;
                }

                locator = next;
            }

            return locator;
        }

        private void CheckCodeword(ReadOnlySpan<byte> codeword, ReadOnlySpan<int> erasures)
        {
            if (codeword.Length <= _ParityBytes || codeword.Length > _MaximumCodewordLength)
                throw new ArgumentException("The codeword must be " + (_ParityBytes + 1) + " to 255 bytes long, but has " + codeword.Length + ".", nameof(codeword));

            bool[] seen = new bool[codeword.Length];

            for (int i = 0; i < erasures.Length; i++)
            {
                if (erasures[i] < 0 || erasures[i] >= codeword.Length)
                    throw new ArgumentException("Position " + erasures[i] + " is not in the codeword.", nameof(erasures));
                if (seen[erasures[i]]) throw new ArgumentException("Position " + erasures[i] + " is in the list more than once.", nameof(erasures));
                seen[erasures[i]] = true;
            }
        }

        #endregion
    }
}
