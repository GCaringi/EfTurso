using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace Microsoft.EntityFrameworkCore.Query;

#nullable disable

/// <summary>
/// Northwind joins, <c>FullJoin</c> of EF Core 11 included (#165).
/// The overrides are the ones of the Sqlite provider (<c>NorthwindJoinQuerySqliteTest</c>), whose pipeline this provider reuses.
/// </summary>
[Collection("Cloud")]
[TursoCloudCondition]
public class TursoNorthwindJoinQueryTest : NorthwindJoinQueryRelationalTestBase<TursoNorthwindQueryFixture<NoopModelCustomizer>>
{
    public TursoNorthwindJoinQueryTest(
        TursoNorthwindQueryFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        Fixture.TestSqlLoggerFactory.SetTestOutputHelper(testOutputHelper);
    }

    public override Task FullJoin(bool async)
        => FullJoinOnAnIndexedColumn(() => base.FullJoin(async));

    public override Task FullJoin_with_unmatched_rows_on_both_sides(bool async)
        => FullJoinOnAnIndexedColumn(() => base.FullJoin_with_unmatched_rows_on_both_sides(async));

    // Turso Database 0.8.3, the version for local files, refuses a FULL JOIN whose second table has an index on the column.
    private static async Task FullJoinOnAnIndexedColumn(Func<Task> test)
    {
        if (!(TursoTestTarget.IsTursoDatabase && TursoTestTarget.IsLocalFile))
        {
            await test();
            return;
        }

        var error = await Assert.ThrowsAnyAsync<TursoException>(test);
        Assert.Contains("FULL OUTER JOIN requires an equality condition", error.Message, StringComparison.Ordinal);
    }

    public override Task SelectMany_with_client_eval(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_with_client_eval(async));

    public override Task SelectMany_with_client_eval_with_collection_shaper(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_with_client_eval_with_collection_shaper(async));

    public override Task SelectMany_with_client_eval_with_collection_shaper_ignored(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_with_client_eval_with_collection_shaper_ignored(async));

    public override Task SelectMany_with_selecting_outer_entity(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_with_selecting_outer_entity(async));

    public override Task SelectMany_with_selecting_outer_element(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_with_selecting_outer_element(async));

    public override Task SelectMany_with_selecting_outer_entity_column_and_inner_column(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.SelectMany_with_selecting_outer_entity_column_and_inner_column(async));

    public override Task Take_in_collection_projection_with_FirstOrDefault_on_top_level(bool async)
        => UnsupportedQueryAssert.ApplyNotSupported(() => base.Take_in_collection_projection_with_FirstOrDefault_on_top_level(async));

    // The base class expects a failure, but SQLite translates it: a BLOB is read as a list of bytes.
    public override async Task Join_local_bytes_closure_is_cached_correctly(bool async)
    {
        foreach (var ids in new byte[][] { [1, 2], [3] })
        {
            await AssertQueryScalar(
                async,
                ss => from e in ss.Set<Employee>()
                      join id in ids on e.EmployeeID equals id
                      select e.EmployeeID);
        }
    }
}
