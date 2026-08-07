using Microsoft.EntityFrameworkCore.TestUtilities;
using Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;
using Xunit.Abstractions;
using Xunit;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Fase 5 conformance (§8 focus): AsSplitQuery + AsNoTracking Include against Turso Cloud.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoNorthwindSplitIncludeNoTrackingQueryTest
    : NorthwindSplitIncludeNoTrackingQueryTestBase<TursoNorthwindQueryFixture<NoopModelCustomizer>>
{
    public TursoNorthwindSplitIncludeNoTrackingQueryTest(
        TursoNorthwindQueryFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }
}
