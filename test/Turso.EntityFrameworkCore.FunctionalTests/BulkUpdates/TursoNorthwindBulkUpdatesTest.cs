using Microsoft.EntityFrameworkCore.TestUtilities;
using Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.EntityFrameworkCore.BulkUpdates;

#nullable disable

/// <summary>
/// Fase 5 conformance: Northwind bulk updates/deletes (<c>ExecuteUpdateAsync</c>/<c>ExecuteDeleteAsync</c>)
/// against Turso Cloud, inheriting the official <c>NorthwindBulkUpdatesRelationalTestBase</c>.
/// Gated by <c>[Collection("Cloud")]</c> and skipped (not failed) when TURSO_URL/TURSO_TOKEN are unset.
///
/// Only the overrides that change <em>behavior</em> are redeclared (the SQLite-family pipeline cannot
/// translate APPLY; <c>UPDATE ... FROM ... LEFT JOIN</c> is broken on the SQLite engine — issue #28886).
/// SQL-baseline assertions from <c>NorthwindBulkUpdatesSqliteTest</c> are intentionally omitted; the
/// SQL generator is the same Sqlite one, so baselines would be pure duplication at this stage.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoNorthwindBulkUpdatesTest(
    TursoNorthwindBulkUpdatesFixture<NoopModelCustomizer> fixture,
    ITestOutputHelper testOutputHelper)
    : NorthwindBulkUpdatesRelationalTestBase<TursoNorthwindBulkUpdatesFixture<NoopModelCustomizer>>(fixture, testOutputHelper)
{
    // The Sqlite query pipeline (reused by this provider) rejects APPLY at translation time with
    // SqliteStrings.ApplyNotSupported — the same six tests are overridden in
    // NorthwindBulkUpdatesSqliteTest; we assert the identical message.
    public override Task Delete_with_cross_apply(bool async)
        => AssertApplyNotSupported(() => base.Delete_with_cross_apply(async));

    public override Task Delete_with_outer_apply(bool async)
        => AssertApplyNotSupported(() => base.Delete_with_outer_apply(async));

    public override Task Update_with_cross_apply_set_constant(bool async)
        => AssertApplyNotSupported(() => base.Update_with_cross_apply_set_constant(async));

    public override Task Update_with_outer_apply_set_constant(bool async)
        => AssertApplyNotSupported(() => base.Update_with_outer_apply_set_constant(async));

    public override Task Update_with_cross_join_cross_apply_set_constant(bool async)
        => AssertApplyNotSupported(() => base.Update_with_cross_join_cross_apply_set_constant(async));

    public override Task Update_with_cross_join_outer_apply_set_constant(bool async)
        => AssertApplyNotSupported(() => base.Update_with_cross_join_outer_apply_set_constant(async));

    // UPDATE ... FROM ... JOIN variants are broken on the SQLite engine (issue #28886): the engine
    // rejects or mis-evaluates an UPDATE whose FROM clause re-uses the target table. Turso/libSQL
    // runs the same engine and the same Sqlite UPDATE SQL generator, so these are skipped exactly
    // like NorthwindBulkUpdatesSqliteTest does (Update_with_two_inner_joins hits the target-table
    // self-join: "no such column: o.OrderID" from the engine).
    [ConditionalTheory(Skip = "Issue#28886"), MemberData(nameof(IsAsyncData))]
    public override Task Update_with_cross_join_left_join_set_constant(bool async)
        => base.Update_with_cross_join_left_join_set_constant(async);

    [ConditionalTheory(Skip = "Issue#28886"), MemberData(nameof(IsAsyncData))]
    public override Task Update_with_two_inner_joins(bool async)
        => base.Update_with_two_inner_joins(async);

    private static async Task AssertApplyNotSupported(Func<Task> test)
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(test);
        Assert.Equal(
            "Translating this query requires the SQL APPLY operation, which is not supported on SQLite.",
            exception.Message);
    }
}
