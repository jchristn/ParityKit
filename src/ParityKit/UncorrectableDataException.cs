namespace ParityKit
{
    using System;

    /// <summary>
    /// Thrown when a codeword has more damage than its parity bytes can correct.
    /// </summary>
    public class UncorrectableDataException : InvalidOperationException
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">The error message.</param>
        public UncorrectableDataException(string message)
            : base(message)
        {
        }
    }
}
