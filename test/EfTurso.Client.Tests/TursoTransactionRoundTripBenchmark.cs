using System.Diagnostics;
using EfTurso.TestInfrastructure;
using Xunit;
using Xunit.Abstractions;

namespace EfTurso.Client.Tests;

/// <summary>
/// How long a small write transaction takes (#43): BEGIN, a few INSERTs, COMMIT, repeated. It runs in the cloud gate
/// (<c>CloudSmoke</c>) so the round trips are measured against the real service, and writes its numbers to the test
/// output and to the workflow summary. It asserts only that the rows are there: the numbers are for people.
/// </summary>
[Trait("Category", "CloudSmoke")]
public class TursoTransactionRoundTripBenchmark(ITestOutputHelper output)
{
    private const int Transactions = 20;
    private const int StatementsPerTransaction = 3;
    private const int SingleStatementTransactions = 30;

    private static void Run(TursoConnection connection, string sql, System.Data.Common.DbTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Count(TursoConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [TursoFact]
    public void A_small_write_transaction_costs_this_much()
    {
        var table = "bench_tx_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER PRIMARY KEY AUTOINCREMENT, v TEXT)");
        try
        {
            // A warm-up, so the connection and TLS setup are not counted.
            using (var warm = connection.BeginTransaction())
            {
                Run(connection, $"INSERT INTO {table} (v) VALUES ('warm')", warm);
                warm.Commit();
            }

            var writes = Stopwatch.StartNew();
            for (var t = 0; t < Transactions; t++)
            {
                using var transaction = connection.BeginTransaction();
                for (var s = 0; s < StatementsPerTransaction; s++)
                {
                    Run(connection, $"INSERT INTO {table} (v) VALUES ('t{t}s{s}')", transaction);
                }

                transaction.Commit();
            }

            writes.Stop();

            var empty = Stopwatch.StartNew();
            for (var t = 0; t < Transactions; t++)
            {
                using var transaction = connection.BeginTransaction();
                transaction.Commit();
            }

            empty.Stop();

            // The shortest useful transaction: BEGIN, one INSERT, COMMIT. This is where the saved round trip shows most.
            var single = Stopwatch.StartNew();
            for (var t = 0; t < SingleStatementTransactions; t++)
            {
                using var transaction = connection.BeginTransaction();
                Run(connection, $"INSERT INTO {table} (v) VALUES ('one{t}')", transaction);
                transaction.Commit();
            }

            single.Stop();

            // One round trip as it is right now: a statement outside a transaction is one request, and a write like the ones
            // of the transactions. Network latency changes from run to run, so the transactions are also given in round
            // trips, which is what the change is about.
            var rtts = Stopwatch.StartNew();
            for (var i = 0; i < Transactions; i++)
            {
                Run(connection, $"INSERT INTO {table} (v) VALUES ('rtt{i}')");
            }

            rtts.Stop();
            var roundTrip = rtts.Elapsed.TotalMilliseconds / Transactions;
            Assert.Equal(1 + Transactions * StatementsPerTransaction + SingleStatementTransactions + Transactions, Count(connection, table));

            Report($"one round trip (an INSERT outside a transaction): {roundTrip:F0} ms; "
                + $"{Transactions} transactions of {StatementsPerTransaction} INSERTs (BEGIN ... COMMIT): "
                + $"{writes.Elapsed.TotalMilliseconds / Transactions:F0} ms each = {writes.Elapsed.TotalMilliseconds / Transactions / roundTrip:F1} round trips; "
                + $"{SingleStatementTransactions} transactions of 1 INSERT: {single.Elapsed.TotalMilliseconds / SingleStatementTransactions:F0} ms each = {single.Elapsed.TotalMilliseconds / SingleStatementTransactions / roundTrip:F1} round trips; "
                + $"{Transactions} empty transactions: {empty.Elapsed.TotalMilliseconds / Transactions:F0} ms each = {empty.Elapsed.TotalMilliseconds / Transactions / roundTrip:F1} round trips.");
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    // The numbers go to the test output, and to the workflow summary when the test runs on GitHub Actions.
    private void Report(string line)
    {
        output.WriteLine("#43 benchmark: " + line);
        var summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(summary))
        {
            var target = Environment.GetEnvironmentVariable("TURSO_TEST_TARGET") ?? "local";
            File.AppendAllText(summary, $"**#43 benchmark ({target})**: {line}{Environment.NewLine}{Environment.NewLine}");
        }
    }
}
