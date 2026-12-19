namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    using Touchstone.Core;

    /// <summary>
    /// Shared ParityKit suites used by every test host.
    /// </summary>
    public sealed class ParityKitSuites : ITestSuiteProvider
    {
        /// <summary>
        /// All suites, with fresh descriptors on each access.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new[]
                {
                    GaloisFieldSuite.Create(),
                    ErasureCoderSuite.Create(),
                    StreamSuite.Create(),
                    ErrorCorrectorSuite.Create()
                };
            }
        }

        /// <inheritdoc />
        public IReadOnlyList<TestSuiteDescriptor> Suites
        {
            get { return All; }
        }

        internal static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Action action)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, (CancellationToken token) =>
            {
                action();
                return Task.CompletedTask;
            });
        }
    }
}
