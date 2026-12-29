using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit.Abstractions;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Fase 5 conformance: Northwind GroupBy queries against Turso Cloud, inheriting the official
/// <c>NorthwindGroupByQueryRelationalTestBase</c>. Gated by <c>[Collection("Cloud")]</c> and skipped
/// (not failed) when the selected test target is unavailable.
///
/// Only the overrides that change <em>behavior</em> are redeclared, mirroring
/// <c>NorthwindGroupByQuerySqliteTest</c> (the Sqlite pipeline reused by this provider cannot
/// translate APPLY). SQL-baseline assertions are intentionally omitted, same as the bulk-updates
/// suite: the SQL generator is the same Sqlite one, so baselines would be pure duplication.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoNorthwindGroupByQueryTest : NorthwindGroupByQueryRelationalTestBase<TursoNorthwindQueryFixture<NoopModelCustomizer>>
{
    public TursoNorthwindGroupByQueryTest(
        TursoNorthwindQueryFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    // Turso Database 0.8.3, the version for local files, refuses an aggregate of the outer query inside a subquery.
    public override async Task GroupBy_with_aggregate_containing_complex_where(bool async)
    {
        if (!(TursoTestTarget.IsTursoDatabase && TursoTestTarget.IsLocalFile))
        {
            await base.GroupBy_with_aggregate_containing_complex_where(async);
            return;
        }

        var error = await Assert.ThrowsAnyAsync<TursoException>(() => base.GroupBy_with_aggregate_containing_complex_where(async));
        Assert.Contains("misuse of aggregate", error.Message, StringComparison.Ordinal);
    }

    // The Sqlite query pipeline (reused by this provider) rejects APPLY at translation time with
    // SqliteStrings.ApplyNotSupported — the same tests are overridden in
    // NorthwindGroupByQuerySqliteTest; we assert the identical message.
    public override Task Select_uncorrelated_collection_with_groupby_works(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Select_uncorrelated_collection_with_groupby_works(async));

    public override Task Select_uncorrelated_collection_with_groupby_when_outer_is_distinct(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Select_uncorrelated_collection_with_groupby_when_outer_is_distinct(async));

    public override Task Select_uncorrelated_collection_with_groupby_multiple_collections_work(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Select_uncorrelated_collection_with_groupby_multiple_collections_work(async));

    public override Task AsEnumerable_in_subquery_for_GroupBy(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.AsEnumerable_in_subquery_for_GroupBy(async));

    public override Task Complex_query_with_groupBy_in_subquery1(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Complex_query_with_groupBy_in_subquery1(async));

    public override Task Complex_query_with_groupBy_in_subquery2(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Complex_query_with_groupBy_in_subquery2(async));

    public override Task Complex_query_with_groupBy_in_subquery3(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Complex_query_with_groupBy_in_subquery3(async));

    public override Task Complex_query_with_groupBy_in_subquery4(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Complex_query_with_groupBy_in_subquery4(async));

    public override Task Complex_query_with_group_by_in_subquery5(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Complex_query_with_group_by_in_subquery5(async));

    public override Task Select_nested_collection_with_groupby(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Select_nested_collection_with_groupby(async));

    public override Task Select_correlated_collection_after_GroupBy_aggregate_when_identifier_changes_to_complex(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(
            () => base.Select_correlated_collection_after_GroupBy_aggregate_when_identifier_changes_to_complex(async));
}
