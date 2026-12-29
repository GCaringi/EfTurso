using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>
/// Probe for #95: what happens to a write from a second connection while the first one holds an open
/// write transaction. The answer decides whether a migration lock heartbeat can work. Tagged
/// CloudSmoke so the release gate runs it on Turso Cloud, where the behavior is not known yet.
/// </summary>
[Trait("Category", "CloudSmoke")]
public class CloudConcurrentWriterTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static string UniqueTableName => "cloud_writer_probe_" + Guid.NewGuid().ToString("N")[..8];

    private static void Execute(TursoConnection connection, string sql, System.Data.Common.DbTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    // The observed behavior is what #95 needs: it goes to the workflow summary when the test runs on GitHub Actions.
    private void Observe(string observation)
    {
        output.WriteLine("#95 probe: " + observation);
        var summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(summary))
        {
            var target = Environment.GetEnvironmentVariable("TURSO_TEST_TARGET") ?? "local";
            File.AppendAllText(summary, $"**#95 probe ({target})**: {observation}{Environment.NewLine}{Environment.NewLine}");
        }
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
                Observe(failure is null
                    ? $"the second write SUCCEEDED after {waited.TotalMilliseconds:F0} ms while the first transaction was open."
                    : $"the second write FAILED FAST after {waited.TotalMilliseconds:F0} ms: {failure.GetType().Name}: {failure.Message}");
                Assert.True(
                    failure is not null,
                    $"The second connection wrote after {waited.TotalMilliseconds:F0} ms while the first transaction was still open.");
            }

            var committed = DateTime.UtcNow;
            transaction.Commit();
            var late = await Record.ExceptionAsync(() => write.WaitAsync(TimeSpan.FromSeconds(30)));
            if (!finishedEarly)
            {
                Observe(late is null
                    ? $"the second write WAITED for the open transaction: still pending after {waited.TotalMilliseconds:F0} ms, completed {(DateTime.UtcNow - committed).TotalMilliseconds:F0} ms after the commit."
                    : $"the second write was still pending after {waited.TotalMilliseconds:F0} ms and then FAILED: {late.GetType().Name}: {late.Message}");
            }
        }
        finally
        {
            Execute(first, $"DROP TABLE IF EXISTS {table}");
        }
    }

    /// <summary>
    /// Pins a limit (#245): a transaction starts without a lock, so if it only reads and another connection then
    /// writes, its own write is refused at once. Rolling back and starting again works.
    /// </summary>
    [TursoFact]
    public void A_transaction_that_has_read_cannot_write_after_another_connection_wrote()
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

            using (var transaction = first.BeginTransaction())
            {
                using (var read = first.CreateCommand())
                {
                    read.Transaction = transaction;
                    read.CommandText = $"SELECT value FROM {table}";
                    Assert.Equal("start", read.ExecuteScalar());
                }

                Execute(second, $"UPDATE {table} SET value = 'second'");

                var error = Assert.Throws<HranaException>(() => Execute(first, $"UPDATE {table} SET value = 'first'", transaction));
                Assert.Equal("SQLITE_BUSY", error.HranaCode);
                Assert.True(error.IsTransient);
                transaction.Rollback();
            }

            using (var transaction = first.BeginTransaction())
            {
                Execute(first, $"UPDATE {table} SET value = 'first'", transaction);
                transaction.Commit();
            }
        }
        finally
        {
            Execute(first, $"DROP TABLE IF EXISTS {table}");
        }
    }
}
