namespace ParityKit
{
    using System;

    /// <summary>
    /// Thrown when fewer shards are available than the number of data shards, so nothing can be recovered.
    /// </summary>
    public class InsufficientShardsException : InvalidOperationException
    {
        /// <summary>
        /// The number of shards that recovery needs.
        /// </summary>
        public int Required { get; }

        /// <summary>
        /// The number of shards that were available.
        /// </summary>
        public int Available { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="required">The number of shards that recovery needs.</param>
        /// <param name="available">The number of shards that were available.</param>
        public InsufficientShardsException(int required, int available)
            : base("Recovery needs " + required + " shards, but only " + available + " are available.")
        {
            Required = required;
            Available = available;
        }
    }
}
