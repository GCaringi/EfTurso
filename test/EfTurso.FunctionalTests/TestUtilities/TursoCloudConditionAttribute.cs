namespace EfTurso.FunctionalTests.TestUtilities;

/// <summary>
/// Marker attribute that gates a test class (or method/assembly) behind an available Turso test target
/// (local sqld by default, Turso Cloud with TURSO_TEST_TARGET=cloud).
///
/// It is consumed by <see cref="TursoCloudConditionFramework"/> at test-discovery time: when
/// the target is not available, every test case discovered for a marked class is replaced by
/// a discovery-time-skipped case, so xUnit reports each test as <i>skipped</i> with its proper name
/// (mirroring what <c>TursoFact</c> does for the hand-written tests).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Assembly)]
public sealed class TursoCloudConditionAttribute : Attribute
{
}
