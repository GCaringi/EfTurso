using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>
/// <c>Streaming=true</c> against a real server (#145). Tagged CloudSmoke: sqld and Turso Cloud behave differently with
/// cursors, for example when a statement does not parse.
/// </summary>
[Trait("Category", "CloudSmoke")]
public class CloudStreamingTests
{
    private const int Rows = 3000;

    [TursoFact]
    public async Task Rows_are_streamed()
    {
        var table = "cloud_streaming_" + Guid.NewGuid().ToString("N")[..8];
        var all = $"SELECT a.id * 100 + b.id AS n, a.pad FROM {table} AS a, {table} AS b LIMIT {Rows}";
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString + ";Streaming=true");
        await connection.OpenAsync();
        await Run($"CREATE TABLE {table} (id INTEGER PRIMARY KEY, pad TEXT)");
        try
        {
            await Run($"INSERT INTO {table} (pad) VALUES " + string.Join(",", Enumerable.Repeat("(hex(zeroblob(500)))", 60)));

            // Every row, with another command on the same connection in the middle.
            await using (var command = new TursoCommand(all, connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                var numbers = new HashSet<long>();
                while (await reader.ReadAsync())
                {
                    Assert.Equal(1000, reader.GetString(1).Length);
                    Assert.True(numbers.Add(reader.GetInt64(0)));
                    if (numbers.Count == 10)
                    {
                        await Run($"UPDATE {table} SET pad = pad WHERE id = 1");
                    }
                }

                Assert.Equal(Rows, numbers.Count);
            }

            // Closed early: nothing stays locked for the next statements.
            await using (var command = new TursoCommand(all, connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
            }

            await Run($"UPDATE {table} SET pad = pad WHERE id = 2");

            // An error after the first rows, and errors before them.
            await using (var command = new TursoCommand(
                $"SELECT CASE WHEN id < 3 THEN id ELSE abs(-9223372036854775807 - 1) END FROM {table} ORDER BY id", connection))
            await using (var reader = await command.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.True(await reader.ReadAsync());
                Assert.Contains("overflow", (await Assert.ThrowsAsync<HranaException>(() => reader.ReadAsync())).Message, StringComparison.Ordinal);
            }

            foreach (var wrong in new[] { "SELECT FROM WHERE", $"SELECT missing FROM {table}", "SELECT 1; SELECT 2" })
            {
                await using var command = new TursoCommand(wrong, connection);
                var ex = await Assert.ThrowsAsync<HranaException>(() => command.ExecuteReaderAsync());
                Assert.NotNull(ex.HranaCode);
                Assert.False(ex.IsTransient);
            }

            // In a transaction the result is read whole, so another command can run while the reader is open. It writes
            // first, to hold the write lock: the test classes that run in parallel write to the same database, and a
            // transaction that has only read could no longer write after them (#245).
            await using (var transaction = (TursoTransaction)await connection.BeginTransactionAsync())
            {
                await using (var update = new TursoCommand($"UPDATE {table} SET pad = pad WHERE id = 1", connection) { Transaction = transaction })
                {
                    Assert.Equal(1, await update.ExecuteNonQueryAsync());
                }

                await using var command = new TursoCommand($"SELECT id FROM {table}", connection) { Transaction = transaction };
                await using (var reader = await command.ExecuteReaderAsync())
                {
                    Assert.True(await reader.ReadAsync());
                    await using var insert = new TursoCommand($"INSERT INTO {table} (pad) VALUES ('x')", connection) { Transaction = transaction };
                    Assert.Equal(1, await insert.ExecuteNonQueryAsync());
                    Assert.True(await reader.ReadAsync());
                }

                await transaction.RollbackAsync();
            }
        }
        finally
        {
            await Run($"DROP TABLE {table}");
        }

        async Task Run(string sql)
        {
            await using var command = new TursoCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
