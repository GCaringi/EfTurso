using EfTurso.TestInfrastructure;
using Xunit;

namespace EfTurso.Data.Tests;

/// <summary>
/// Probe for #95: what happens to a write from a second connection while the first one holds an open
/// write transaction. The answer decides whether a migration lock heartbeat can work. Tagged
/// CloudSmoke so the release gate runs it on Turso Cloud, where the behavior is not known yet.
/// </summary>
[Trait("Category", "CloudSmoke")]
public class CloudConcurrentWriterTests
{
    private static string UniqueTableName => "cloud_writer_probe_" + Guid.NewGuid().ToString("N")[..8];

    private static void Execute(TursoConnection connection, string sql, System.Data.Common.DbTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [TursoFact]
    public async Task A_write_from_a_second_connection_does_not_complete_before_the_open_transaction_commits()
    {
        var table = UniqueTableName;
        using var first = new TursoConnection(TursoTestTarget.ConnectionString);
        using var second = new TursoConnection(TursoTestTarget.ConnectionString);
        first.Open();
        second.Open();
        try
        {
            Execute(first, $"CREATE TABLE {table} (id INTEGER PRIMARY KEY, value TEXT)");
            Execute(first, $"INSERT INTO {table} VALUES (1, 'start')");

            using var transaction = first.BeginTransaction();
            Execute(first, $"UPDATE {table} SET value = 'first' WHERE id = 1", transaction);

            var started = DateTime.UtcNow;
            var write = Task.Run(() => Execute(second, $"UPDATE {table} SET value = 'second' WHERE id = 1"));

            // Finished here means the server let a second writer through while the first transaction was
            // still open, or failed it fast: record which in #95 before building a heartbeat on it.
            var finishedEarly = await Task.WhenAny(write, Task.Delay(TimeSpan.FromSeconds(2))) == write;
            var waited = DateTime.UtcNow - started;

            if (finishedEarly)
            {
                // A fast failure (for example SQLITE_BUSY) is acceptable, a fast success is not.
                var failure = await Record.ExceptionAsync(() => write);
                Assert.True(
                    failure is not null,
                    $"The second connection wrote after {waited.TotalMilliseconds:F0} ms while the first transaction was still open.");
            }

            transaction.Commit();
            await Record.ExceptionAsync(() => write.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            Execute(first, $"DROP TABLE IF EXISTS {table}");
        }
    }
}
