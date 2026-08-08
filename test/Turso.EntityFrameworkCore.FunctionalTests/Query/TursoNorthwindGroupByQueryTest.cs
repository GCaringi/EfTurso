using Microsoft.EntityFrameworkCore.TestUtilities;
using Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;
using Xunit.Abstractions;
using Xunit;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Fase 5 conformance: Northwind GroupBy queries against Turso Cloud, inheriting the official
/// <c>NorthwindGroupByQueryRelationalTestBase</c>. Gated by <c>[Collection("Cloud")]</c> and skipped
/// (not failed) when TURSO_URL/TURSO_TOKEN are unset.
///
/// Only the overrides that change <em>behavior</em> are redeclared, mirroring
/// <c>NorthwindGroupByQuerySqliteTest</c> (the Sqlite pipeline reused by this provider cannot
/// translate APPLY). SQL-baseline assertions are intentionally omitted, same as the bulk-updates
/// suite: the SQL generator is the same Sqlite one, so baselines would be pure duplication.
///
/// One Turso-specific deviation: <c>Odata_groupby_empty_key</c> is <em>skipped</em> (upstream Sqlite
/// runs it) because its generated SQL calls the <c>ef_sum</c> aggregate, which
/// <c>Microsoft.EntityFrameworkCore.Sqlite</c> registers as a CLR callback only on native
/// <c>Microsoft.Data.Sqlite</c> connections — over Hrana (Turso Cloud) there is no UDF registration,
/// so the server answers "no such function: ef_sum". See TRANSLATION_STATUS.md.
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

    // The Sqlite query pipeline (reused by this provider) rejects APPLY at translation time with
    // SqliteStrings.ApplyNotSupported — the same tests are overridden in
    // NorthwindGroupByQuerySqliteTest; we assert the identical message.
    public override Task Select_uncorrelated_collection_with_groupby_works(bool async)
        => AssertApplyNotSupported(() => base.Select_uncorrelated_collection_with_groupby_works(async));

    public override Task Select_uncorrelated_collection_with_groupby_when_outer_is_distinct(bool async)
        => AssertApplyNotSupported(() => base.Select_uncorrelated_collection_with_groupby_when_outer_is_distinct(async));

    public override Task Select_uncorrelated_collection_with_groupby_multiple_collections_work(bool async)
        => AssertApplyNotSupported(() => base.Select_uncorrelated_collection_with_groupby_multiple_collections_work(async));

    public override Task AsEnumerable_in_subquery_for_GroupBy(bool async)
        => AssertApplyNotSupported(() => base.AsEnumerable_in_subquery_for_GroupBy(async));

    public override Task Complex_query_with_groupBy_in_subquery1(bool async)
        => AssertApplyNotSupported(() => base.Complex_query_with_groupBy_in_subquery1(async));

    public override Task Complex_query_with_groupBy_in_subquery2(bool async)
        => AssertApplyNotSupported(() => base.Complex_query_with_groupBy_in_subquery2(async));

    public override Task Complex_query_with_groupBy_in_subquery3(bool async)
        => AssertApplyNotSupported(() => base.Complex_query_with_groupBy_in_subquery3(async));

    public override Task Complex_query_with_groupBy_in_subquery4(bool async)
        => AssertApplyNotSupported(() => base.Complex_query_with_groupBy_in_subquery4(async));

    public override Task Complex_query_with_group_by_in_subquery5(bool async)
        => AssertApplyNotSupported(() => base.Complex_query_with_group_by_in_subquery5(async));

    public override Task Select_nested_collection_with_groupby(bool async)
        => AssertApplyNotSupported(() => base.Select_nested_collection_with_groupby(async));

    public override Task Select_correlated_collection_after_GroupBy_aggregate_when_identifier_changes_to_complex(bool async)
        => AssertApplyNotSupported(
            () => base.Select_correlated_collection_after_GroupBy_aggregate_when_identifier_changes_to_complex(async));

    // Turso Cloud deviation (see class doc): the generated SQL needs the ef_sum aggregate, which is a
    // CLR callback registered by Microsoft.EntityFrameworkCore.Sqlite only on native
    // Microsoft.Data.Sqlite connections. Over Hrana the server has no such function, so the query
    // cannot execute at all — unlike upstream, where it runs against a local native SQLite.
    [ConditionalTheory(Skip = "ef_sum aggregate not available over Hrana (no UDF registration on Turso Cloud)"), MemberData(nameof(IsAsyncData))]
    public override Task Odata_groupby_empty_key(bool async)
        => base.Odata_groupby_empty_key(async);

    private static async Task AssertApplyNotSupported(Func<Task> test)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(test);
        Assert.Equal(
            "Translating this query requires the SQL APPLY operation, which is not supported on SQLite.",
            exception.Message);
    }
}
