namespace ParityKit
{
    using System;

    /// <summary>
    /// Arithmetic in GF(2^8) with the polynomial x^8 + x^4 + x^3 + x^2 + 1 (0x11D) and the generator 2.
    /// Addition and subtraction are both exclusive or. All members are thread-safe.
    /// </summary>
    public static class GaloisField256
    {
        /// <summary>
        /// The field polynomial, 0x11D.
        /// </summary>
        public static int Polynomial
        {
            get { return _Polynomial; }
        }

        /// <summary>
        /// For each factor, the products with 0 to 15, then the products with 0, 16, 32, up to 240.
        /// </summary>
        internal static ReadOnlySpan<byte> NibbleProducts
        {
            get { return _NibbleProducts; }
        }

        private const int _Polynomial = 0x11D;
        private static readonly byte[] _Exponentials = BuildExponentials();
        private static readonly byte[] _Logarithms = BuildLogarithms();
        private static readonly byte[] _NibbleProducts = BuildNibbleProducts();

        /// <summary>
        /// Add two elements. Subtraction is the same operation.
        /// </summary>
        /// <param name="left">The first element.</param>
        /// <param name="right">The second element.</param>
        /// <returns>The sum.</returns>
        public static byte Add(byte left, byte right)
        {
            return (byte)(left ^ right);
        }

        /// <summary>
        /// Multiply two elements.
        /// </summary>
        /// <param name="left">The first element.</param>
        /// <param name="right">The second element.</param>
        /// <returns>The product.</returns>
        public static byte Multiply(byte left, byte right)
        {
            if (left == 0 || right == 0) return 0;
            return _Exponentials[_Logarithms[left] + _Logarithms[right]];
        }

        /// <summary>
        /// Divide one element by another.
        /// </summary>
        /// <param name="dividend">The element to divide.</param>
        /// <param name="divisor">The element to divide by. Must not be 0.</param>
        /// <returns>The quotient.</returns>
        /// <exception cref="DivideByZeroException">Thrown when the divisor is 0.</exception>
        public static byte Divide(byte dividend, byte divisor)
        {
            if (divisor == 0) throw new DivideByZeroException("Division by 0 is not defined in GF(2^8).");
            if (dividend == 0) return 0;
            return _Exponentials[_Logarithms[dividend] + 255 - _Logarithms[divisor]];
        }

        /// <summary>
        /// The multiplicative inverse of an element.
        /// </summary>
        /// <param name="value">The element. Must not be 0.</param>
        /// <returns>The inverse.</returns>
        /// <exception cref="DivideByZeroException">Thrown when the element is 0.</exception>
        public static byte Inverse(byte value)
        {
            return Divide(1, value);
        }

        /// <summary>
        /// The generator 2 raised to a power.
        /// </summary>
        /// <param name="exponent">The exponent. Any value is valid: powers repeat every 255.</param>
        /// <returns>The power of the generator.</returns>
        public static byte Exponential(int exponent)
        {
            int reduced = exponent % 255;
            if (reduced < 0) reduced += 255;
            return _Exponentials[reduced];
        }

        private static byte[] BuildExponentials()
        {
            byte[] result = new byte[510];
            int value = 1;

            for (int i = 0; i < 255; i++)
            {
                result[i] = (byte)value;
                result[i + 255] = (byte)value;
                value <<= 1;
                if (value > 255) value ^= _Polynomial;
            }

            return result;
        }

        private static byte[] BuildLogarithms()
        {
            byte[] result = new byte[256];
            for (int i = 0; i < 255; i++) result[_Exponentials[i]] = (byte)i;
            return result;
        }

        private static byte[] BuildNibbleProducts()
        {
            byte[] result = new byte[256 * 32];

            for (int factor = 0; factor < 256; factor++)
            {
                for (int nibble = 0; nibble < 16; nibble++)
                {
                    result[(factor * 32) + nibble] = Multiply((byte)factor, (byte)nibble);
                    result[(factor * 32) + 16 + nibble] = Multiply((byte)factor, (byte)(nibble << 4));
                }
            }

            return result;
        }
    }
}
