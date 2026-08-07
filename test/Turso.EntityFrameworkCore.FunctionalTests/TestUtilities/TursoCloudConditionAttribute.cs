namespace Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;

/// <summary>
/// Marker attribute that gates a test class (or method/assembly) behind Turso Cloud credentials.
///
/// It is consumed by <see cref="TursoCloudConditionFramework"/> at test-discovery time: when
/// TURSO_URL/TURSO_TOKEN are not set, every test case discovered for a marked class is replaced by
/// a discovery-time-skipped case, so xUnit reports each test as <i>skipped</i> with its proper name
/// (mirroring what <c>CloudFact</c> does for the hand-written tests).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Assembly)]
public sealed class TursoCloudConditionAttribute : Attribute
{
}
