using System.Reflection;
using EfTurso.TestInfrastructure;
using Xunit.v3;

namespace EfTurso.FunctionalTests.TestUtilities;

/// <summary>
/// Gates a test class behind an available Turso test target (local sqld by default, Turso Cloud with
/// TURSO_TEST_TARGET=cloud): when there is none, each of its tests is reported as <i>skipped</i>, with its own name
/// and the reason, like <c>TursoFact</c> does for the hand-written tests.
///
/// The conformance classes inherit their test methods from the EF Core specification tests, so the attribute of the
/// single tests cannot be changed. xunit v3 can skip a running test, which is all this needs (on the .NET 10 line,
/// with xunit v2, it takes a custom test framework).
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class TursoCloudConditionAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
        => Assert.SkipUnless(TursoTestStore.TargetAvailable, TursoTestTarget.SkipReason);
}
