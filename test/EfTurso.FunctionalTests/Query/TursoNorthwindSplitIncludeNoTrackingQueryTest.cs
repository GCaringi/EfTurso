using Microsoft.EntityFrameworkCore.TestUtilities;
using EfTurso.FunctionalTests.TestUtilities;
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

    // The query pipeline reused from Microsoft.EntityFrameworkCore.Sqlite cannot translate the SQL
    // APPLY operation, so these upstream tests fail at translation time on every Sqlite-derived
    // provider, before any request reaches the server. Each one is overridden to assert the exact
    // "not supported" exception (same approach as TursoNorthwindGroupByQueryTest).

    public override Task Filtered_include_with_multiple_ordering(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Filtered_include_with_multiple_ordering(async));

    public override Task Include_collection_with_cross_apply_with_filter(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Include_collection_with_cross_apply_with_filter(async));

    public override Task Include_collection_with_outer_apply_with_filter(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Include_collection_with_outer_apply_with_filter(async));

    public override Task Include_collection_with_outer_apply_with_filter_non_equality(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Include_collection_with_outer_apply_with_filter_non_equality(async));
}
