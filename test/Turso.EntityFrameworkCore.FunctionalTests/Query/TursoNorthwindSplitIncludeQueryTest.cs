using Microsoft.EntityFrameworkCore.TestUtilities;
using Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;
using Xunit.Abstractions;
using Xunit;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Fase 5 conformance (§8 focus): AsSplitQuery / Include with query splitting against Turso Cloud.
/// Exercises sequential multi-command execution over the same Hrana stream.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoNorthwindSplitIncludeQueryTest : NorthwindSplitIncludeQueryTestBase<TursoNorthwindQueryFixture<NoopModelCustomizer>>
{
    public TursoNorthwindSplitIncludeQueryTest(
        TursoNorthwindQueryFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }
}
