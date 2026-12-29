using EfTurso.TestInfrastructure;
using Xunit.Abstractions;
using Xunit.Sdk;

// Replaces the default xunit test framework so that tests in classes marked with
// [TursoCloudCondition] are reported as skipped (instead of failing or vanishing into
// "<unknown test>") when the selected test target (local sqld or Turso Cloud) is not available.
[assembly: TestFramework(
    "EfTurso.FunctionalTests.TestUtilities.TursoCloudConditionFramework",
#if TURSO_DATABASE
    "EfTurso.Database.FunctionalTests")]
#else
    "EfTurso.FunctionalTests")]
#endif

namespace EfTurso.FunctionalTests.TestUtilities;

/// <summary>
/// Custom xunit test framework used to gate the EF conformance-suite classes behind Turso Cloud
/// an available Turso test target.
///
/// Why this exists: the EF spec-test packages mark their (inherited) test methods with
/// <c>[ConditionalTheory]</c>/<c>[ConditionalFact]</c>. Those run-time-skipped test cases
/// (<c>ConditionalTheoryTestCase</c> etc.) do not map back to a test case under
/// xunit.runner.visualstudio, so a run-time skip surfaces as an uncounted "<unknown test> [SKIP]".
/// Instead, when the target is unavailable, this framework rewrites the discovered cases of a
/// <see cref="TursoCloudConditionAttribute"/>-marked class into <c>XunitSkippedDataRowTestCase</c>
/// instances — the same discovery-time-skipped case type used for <c>[Fact(Skip = …)]</c> — which
/// the VSTest adapter reports as a proper named skip. When the target is available, discovery is
/// untouched and the conformance tests run normally.
/// </summary>
public sealed class TursoCloudConditionFramework : XunitTestFramework
{
    public TursoCloudConditionFramework(IMessageSink messageSink)
        : base(messageSink)
    {
    }

    protected override ITestFrameworkDiscoverer CreateDiscoverer(IAssemblyInfo assemblyInfo)
        => new TursoCloudConditionDiscoverer(assemblyInfo, SourceInformationProvider, DiagnosticMessageSink);
}

/// <summary>
/// Discoverer that swaps test cases of credential-gated classes for discovery-time-skipped cases
/// when the selected test target is not available.
/// </summary>
public sealed class TursoCloudConditionDiscoverer : XunitTestFrameworkDiscoverer
{
    public TursoCloudConditionDiscoverer(
        IAssemblyInfo assemblyInfo,
        ISourceInformationProvider sourceProvider,
        IMessageSink diagnosticMessageSink)
        : base(assemblyInfo, sourceProvider, diagnosticMessageSink)
    {
    }

    protected override bool FindTestsForType(
        ITestClass testClass,
        bool includeSourceInformation,
        IMessageBus messageBus,
        ITestFrameworkDiscoveryOptions discoveryOptions)
    {
        var gated = !TursoTestStore.TargetAvailable
            && testClass.Class.GetCustomAttributes(typeof(TursoCloudConditionAttribute)).Any();

        return base.FindTestsForType(
            testClass,
            includeSourceInformation,
            gated ? new SkippedCaseMessageBus(messageBus) : messageBus,
            discoveryOptions);
    }

    private sealed class SkippedCaseMessageBus : IMessageBus
    {
        private static string SkipReason => TursoTestTarget.SkipReason;

        private readonly IMessageBus _inner;

        public SkippedCaseMessageBus(IMessageBus inner)
            => _inner = inner;

        public bool QueueMessage(IMessageSinkMessage message)
        {
            if (message is ITestCaseDiscoveryMessage discovery)
            {
                message = new TestCaseDiscoveryMessage(
                    new XunitSkippedDataRowTestCase(
                        new NullMessageSink(),
                        TestMethodDisplay.ClassAndMethod,
                        TestMethodDisplayOptions.None,
                        discovery.TestCase.TestMethod,
                        SkipReason,
                        discovery.TestCase.TestMethodArguments));
            }

            return _inner.QueueMessage(message);
        }

        public void Dispose()
        {
        }
    }
}
