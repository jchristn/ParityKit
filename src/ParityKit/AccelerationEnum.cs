namespace ParityKit
{
    /// <summary>
    /// The vector instructions that the erasure coder uses on this machine.
    /// </summary>
    public enum AccelerationEnum
    {
        /// <summary>
        /// No vector instructions: one byte at a time.
        /// </summary>
        None = 0,

        /// <summary>
        /// 16 bytes at a time (SSSE3 on x64, AdvSimd on Arm64).
        /// </summary>
        Vector128 = 1,

        /// <summary>
        /// 32 bytes at a time (AVX2 on x64).
        /// </summary>
        Vector256 = 2
    }
}
