using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>
/// Scripts against a real server (#153). Tagged CloudSmoke because the provider relies on two facts about the server:
/// it refuses several statements in one <c>execute</c> with SQL_MANY_STATEMENTS, and it has run none of them.
/// </summary>
[Trait("Category", "CloudSmoke")]
public class CloudScriptTests
{
    private static async Task<object?> ScalarAsync(TursoConnection connection, string sql)
    {
        await using var command = new TursoCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<int> RunScriptAsync(TursoConnection connection, string sql, TursoTransaction? transaction = null)
    {
        await using var command = new TursoCommand(sql, connection) { Transaction = transaction };
        return await command.ExecuteNonQueryAsync();
    }

    // The table has no key, so a statement that ran twice shows as one more row.
    private static async Task RunAsync(Func<TursoConnection, string, Task> test)
    {
        var table = "cloud_script_" + Guid.NewGuid().ToString("N")[..8];
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        try
        {
            await ScalarAsync(connection, $"CREATE TABLE {table} (v TEXT NOT NULL)");
            await test(connection, table);
        }
        finally
        {
            await ScalarAsync(connection, $"DROP TABLE IF EXISTS {table}"); // its triggers go with it
        }
    }

    private static async Task<string> RowsAsync(TursoConnection connection, string table)
        => await ScalarAsync(connection, $"SELECT group_concat(v, '|') FROM (SELECT v FROM {table} ORDER BY rowid)") as string ?? string.Empty;

    [TursoFact]
    public Task Every_statement_runs_once()
        => RunAsync(async (connection, table) =>
        {
            var affected = await RunScriptAsync(connection, $"""
                -- a comment; with a semicolon
                INSERT INTO {table} VALUES ('a;b');
                /* another; one */
                INSERT INTO {table} VALUES ('it''s; fine');
                SELECT count(*) FROM {table};
                """);

            Assert.Equal(-1, affected);
            Assert.Equal("a;b|it's; fine", await RowsAsync(connection, table));
        });

    [TursoFact]
    public Task One_statement_with_semicolons_is_not_a_script()
        => RunAsync(async (connection, table) =>
        {
            Assert.Equal(1, await RunScriptAsync(connection, $"INSERT INTO {table} VALUES ('a;b'); -- the end;"));
            Assert.Equal("a;b", await RowsAsync(connection, table));
        });

    [TursoFact]
    public Task A_script_can_create_a_trigger()
        => RunAsync(async (connection, table) =>
        {
            await RunScriptAsync(connection, $"""
                CREATE TRIGGER {table}_t AFTER INSERT ON {table} WHEN new.v = 'x' BEGIN
                    INSERT INTO {table} VALUES ('first;');
                    INSERT INTO {table} VALUES ('second');
                END;
                INSERT INTO {table} VALUES ('x');
                """);

            Assert.Equal("x|first;|second", await RowsAsync(connection, table));
        });

    [TursoFact]
    public Task A_failure_stops_the_script_and_keeps_what_ran_before()
        => RunAsync(async (connection, table) =>
        {
            var ex = await Assert.ThrowsAsync<HranaException>(() => RunScriptAsync(
                connection, $"INSERT INTO {table} VALUES ('kept'); INSERT INTO {table} VALUES (NULL); INSERT INTO {table} VALUES ('never');"));

            Assert.StartsWith("SQLITE_CONSTRAINT", ex.HranaCode, StringComparison.Ordinal);
            Assert.Equal("kept", await RowsAsync(connection, table));
        });

    [TursoFact]
    public Task A_script_with_its_own_transaction_is_all_or_nothing()
        => RunAsync(async (connection, table) =>
        {
            await Assert.ThrowsAsync<HranaException>(() => RunScriptAsync(
                connection, $"BEGIN TRANSACTION; INSERT INTO {table} VALUES ('undone'); INSERT INTO {table} VALUES (NULL); COMMIT;"));
            Assert.Equal(string.Empty, await RowsAsync(connection, table));

            await RunScriptAsync(
                connection, $"BEGIN TRANSACTION; INSERT INTO {table} VALUES ('a'); INSERT INTO {table} VALUES ('b'); COMMIT;");
            Assert.Equal("a|b", await RowsAsync(connection, table));
        });

    [TursoFact]
    public Task In_a_transaction_a_script_is_rolled_back_with_it()
        => RunAsync(async (connection, table) =>
        {
            var script = $"INSERT INTO {table} VALUES ('a'); INSERT INTO {table} VALUES ('b');";
            await using (var transaction = (TursoTransaction)await connection.BeginTransactionAsync())
            {
                await RunScriptAsync(connection, script, transaction);
                await transaction.RollbackAsync();
            }

            Assert.Equal(string.Empty, await RowsAsync(connection, table));

            await using (var transaction = (TursoTransaction)await connection.BeginTransactionAsync())
            {
                await RunScriptAsync(connection, script, transaction);
                await transaction.CommitAsync();
            }

            Assert.Equal("a|b", await RowsAsync(connection, table));
        });

    [TursoFact]
    public Task A_script_that_ends_the_open_transaction_is_reported()
        => RunAsync(async (connection, table) =>
        {
            await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();

            await Assert.ThrowsAsync<HranaException>(
                () => RunScriptAsync(connection, $"INSERT INTO {table} VALUES ('a'); COMMIT;", transaction));

            await transaction.RollbackAsync();
        });
}
