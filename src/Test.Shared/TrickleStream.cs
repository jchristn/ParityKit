namespace Test.Shared
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    // Returns a few bytes for each read, as a network stream may.
    internal sealed class TrickleStream : MemoryStream
    {
        internal TrickleStream(byte[] data) : base(data, false)
        {
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return base.ReadAsync(buffer.Slice(0, Math.Min(buffer.Length, 7)), cancellationToken);
        }
    }
}
