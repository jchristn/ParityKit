namespace ParityKit
{
    using System;
    using System.Runtime.InteropServices;
    using System.Runtime.Intrinsics;
    using System.Runtime.Intrinsics.Arm;
    using System.Runtime.Intrinsics.X86;

    /// <summary>
    /// The inner loop of the erasure coder.
    /// </summary>
    internal static class GaloisKernel
    {
        internal static AccelerationEnum Acceleration
        {
            get
            {
                if (Avx2.IsSupported) return AccelerationEnum.Vector256;
                if (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported) return AccelerationEnum.Vector128;
                return AccelerationEnum.None;
            }
        }

        /// <summary>
        /// Multiply every source byte by a factor and add the products to the target. The target must be at least as long
        /// as the source.
        /// </summary>
        internal static void MultiplyAdd(byte factor, ReadOnlySpan<byte> source, Span<byte> target)
        {
            if (factor == 0) return;

            int length = source.Length;
            target = target.Slice(0, length);
            ReadOnlySpan<byte> products = GaloisField256.NibbleProducts.Slice(factor * 32, 32);
            int position = 0;

            if (length >= 16 && (Ssse3.IsSupported || AdvSimd.Arm64.IsSupported))
            {
                ref byte sourceStart = ref MemoryMarshal.GetReference(source);
                ref byte targetStart = ref MemoryMarshal.GetReference(target);
                Vector128<byte> low = Vector128.Create(products.Slice(0, 16));
                Vector128<byte> high = Vector128.Create(products.Slice(16, 16));

                if (Avx2.IsSupported && length >= 32)
                {
                    Vector256<byte> wideLow = Vector256.Create(low, low);
                    Vector256<byte> wideHigh = Vector256.Create(high, high);
                    Vector256<byte> wideMask = Vector256.Create((byte)0x0F);

                    for (; position <= length - 32; position += 32)
                    {
                        Vector256<byte> input = Vector256.LoadUnsafe(ref sourceStart, (nuint)position);
                        Vector256<byte> upper = Avx2.ShiftRightLogical(input.AsUInt16(), 4).AsByte() & wideMask;
                        Vector256<byte> product = Avx2.Shuffle(wideLow, input & wideMask) ^ Avx2.Shuffle(wideHigh, upper);
                        Vector256<byte> sum = product ^ Vector256.LoadUnsafe(ref targetStart, (nuint)position);
                        sum.StoreUnsafe(ref targetStart, (nuint)position);
                    }
                }

                Vector128<byte> mask = Vector128.Create((byte)0x0F);

                for (; position <= length - 16; position += 16)
                {
                    Vector128<byte> input = Vector128.LoadUnsafe(ref sourceStart, (nuint)position);
                    Vector128<byte> product;

                    if (AdvSimd.Arm64.IsSupported)
                    {
                        product = AdvSimd.Arm64.VectorTableLookup(low, input & mask)
                            ^ AdvSimd.Arm64.VectorTableLookup(high, AdvSimd.ShiftRightLogical(input, 4));
                    }
                    else
                    {
                        product = Ssse3.Shuffle(low, input & mask)
                            ^ Ssse3.Shuffle(high, Sse2.ShiftRightLogical(input.AsUInt16(), 4).AsByte() & mask);
                    }

                    Vector128<byte> sum = product ^ Vector128.LoadUnsafe(ref targetStart, (nuint)position);
                    sum.StoreUnsafe(ref targetStart, (nuint)position);
                }
            }

            for (; position < length; position++)
            {
                byte value = source[position];
                target[position] ^= (byte)(products[value & 0x0F] ^ products[16 + (value >> 4)]);
            }
        }
    }
}
