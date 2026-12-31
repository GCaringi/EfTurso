using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>State errors, dispose behavior and savepoints of <see cref="TursoTransaction" /> (#36).</summary>
public class TursoTransactionContractTests
{
    // The first request of a transaction carries its BEGIN in front of the statement and get_autocommit after it.
    private const string One = """{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[],"affected_row_count":0,"last_insert_rowid":null}}}""";
    private const string InTransaction = """{"type":"ok","response":{"type":"get_autocommit","is_autocommit":false}}""";
    private const string Ok = "{\"baton\":\"b1\",\"results\":[" + One + "," + One + "," + InTransaction + "]}";

    /// <summary>Answers the first request (the BEGIN and the first statement) and then never answers again.</summary>
    private sealed class AnswersOnlyBeginServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];

        public AnswersOnlyBeginServer()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    _clients.Add(client);
                    var stream = client.GetStream();
                    var answered = false;
                    var buffer = new byte[8192];
                    var received = new StringBuilder();
                    while (true)
                    {
                        var read = await stream.ReadAsync(buffer);
                        if (read == 0)
                        {
                            return;
                        }

                        received.Append(Encoding.UTF8.GetString(buffer, 0, read));
                        if (!answered && RequestIsComplete(received.ToString()))
                        {
                            answered = true;
                            var body = Encoding.UTF8.GetBytes(NewStreamHandler.Answer(received.ToString(), Ok));
                            var head = Encoding.ASCII.GetBytes(
                                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n");
                            await stream.WriteAsync(head);
                            await stream.WriteAsync(body);
                        }
                    }
                }
                catch (Exception)
                {
                    // stopped
                }
            });
        }

        // Headers read and as many body bytes as Content-Length announces (the JSON body is ASCII here).
        private static bool RequestIsComplete(string request)
        {
            var headerEnd = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd < 0)
            {
                return false;
            }

            const string marker = "content-length:";
            var at = request.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0 || at > headerEnd)
            {
                return false;
            }

            var lineEnd = request.IndexOf("\r\n", at, StringComparison.Ordinal);
            var length = int.Parse(request.AsSpan(at + marker.Length, lineEnd - at - marker.Length).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            return request.Length - (headerEnd + 4) >= length;
        }

        public string ConnectionString => $"Server=http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public void Dispose()
        {
            _listener.Stop();
            foreach (var client in _clients)
            {
                client.Dispose();
            }
        }
    }

    private static long Count(TursoConnection connection, string table, TursoTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)command.ExecuteScalar()!;
    }

    private static void Run(TursoConnection connection, string sql, TursoTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    // ---- state errors

    [TursoFact]
    public void Commit_or_Rollback_twice_throws_a_clear_InvalidOperationException_without_a_request()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();

        var committed = connection.BeginTransaction();
        committed.Commit();
        var ex = Assert.Throws<InvalidOperationException>(() => committed.Commit());
        Assert.Contains("already been committed or rolled back", ex.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => committed.Rollback());

        var rolledBack = connection.BeginTransaction();
        rolledBack.Rollback();
        Assert.Throws<InvalidOperationException>(() => rolledBack.Rollback());
        Assert.Throws<InvalidOperationException>(() => rolledBack.Commit());
        Assert.Throws<InvalidOperationException>(() => rolledBack.Save("sp"));
    }

    [TursoFact]
    public async Task The_async_methods_also_reject_a_finished_transaction()
    {
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();

        var transaction = await connection.BeginTransactionAsync();
        await transaction.CommitAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CommitAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.RollbackAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.SaveAsync("sp"));
    }

    [TursoFact]
    public void Connection_is_null_after_the_transaction_is_over_and_Dispose_after_Commit_is_harmless()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();

        var transaction = connection.BeginTransaction();
        Assert.Same(connection, transaction.Connection);

        transaction.Commit();
        Assert.Null(transaction.Connection);
        transaction.Dispose();
    }

    // ---- dispose

    [TursoFact]
    public void Dispose_rolls_back_a_transaction_that_was_not_completed()
    {
        var table = "tx_dispose_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER)");
        try
        {
            using (var transaction = connection.BeginTransaction())
            {
                Run(connection, $"INSERT INTO {table} VALUES (1)", transaction);
            }

            Assert.Equal(0, Count(connection, table));
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    [TursoFact]
    public void Dispose_on_a_closed_connection_does_not_throw_and_keeps_the_reason()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        var transaction = connection.BeginTransaction();

        connection.Close();
        transaction.Dispose(); // must not throw

        Assert.IsType<InvalidOperationException>(((TursoTransaction)transaction).DisposeRollbackFailure);
    }

    [Fact]
    public void Dispose_gives_up_after_a_few_seconds_when_the_server_stops_answering()
    {
        using var server = new AnswersOnlyBeginServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        var transaction = (TursoTransaction)connection.BeginTransaction();
        RunInTransaction(connection, transaction);

        var watch = Stopwatch.StartNew();
        transaction.Dispose();

        // The command timeout is 100 s; the rollback on dispose has its own, much shorter one.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Dispose took {watch.Elapsed}");
        Assert.IsType<TimeoutException>(transaction.DisposeRollbackFailure);
    }

    [Fact]
    public async Task DisposeAsync_gives_up_after_a_few_seconds_when_the_server_stops_answering()
    {
        using var server = new AnswersOnlyBeginServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        var transaction = (TursoTransaction)await connection.BeginTransactionAsync();
        RunInTransaction(connection, transaction);

        var watch = Stopwatch.StartNew();
        await transaction.DisposeAsync();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"DisposeAsync took {watch.Elapsed}");
        Assert.IsType<TimeoutException>(transaction.DisposeRollbackFailure);
    }

    // The BEGIN of a transaction goes out with its first statement, so the transaction needs one before the server has
    // anything to roll back.
    private static void RunInTransaction(TursoConnection connection, TursoTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO t VALUES (1)";
        command.ExecuteNonQuery();
    }

    // ---- savepoints

    [TursoFact]
    public void Rollback_to_a_savepoint_undoes_only_the_work_after_it()
    {
        var table = "tx_savepoint_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER)");
        try
        {
            using var transaction = (TursoTransaction)connection.BeginTransaction();
            Assert.True(transaction.SupportsSavepoints);

            Run(connection, $"INSERT INTO {table} VALUES (1)", transaction);
            transaction.Save("after_first");
            Run(connection, $"INSERT INTO {table} VALUES (2)", transaction);
            Assert.Equal(2, Count(connection, table, transaction));

            transaction.Rollback("after_first");
            Assert.Equal(1, Count(connection, table, transaction));

            // The transaction is still active and can go on and commit.
            Run(connection, $"INSERT INTO {table} VALUES (3)", transaction);
            transaction.Commit();

            Assert.Equal(2, Count(connection, table));
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    [TursoFact]
    public async Task Release_keeps_the_work_and_the_async_savepoint_methods_work()
    {
        var table = "tx_release_" + Guid.NewGuid().ToString("N")[..8];
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        Run(connection, $"CREATE TABLE {table} (id INTEGER)");
        try
        {
            await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();

            // The first write takes the lock. On the new engine a savepoint alone fixes the snapshot, and a write of
            // the test classes that run in parallel would then make the next one fail (#245).
            Run(connection, $"INSERT INTO {table} VALUES (0)", transaction);

            await transaction.SaveAsync("sp1");
            Run(connection, $"INSERT INTO {table} VALUES (1)", transaction);
            await transaction.ReleaseAsync("sp1");

            await transaction.SaveAsync("sp2");
            Run(connection, $"INSERT INTO {table} VALUES (2)", transaction);
            await transaction.RollbackAsync("sp2");

            await transaction.CommitAsync();

            Assert.Equal(2, Count(connection, table));
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }

    [TursoFact]
    public void Savepoint_names_are_quoted_and_validated()
    {
        using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        connection.Open();
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        transaction.Save("odd name\"; DROP TABLE x; --"); // a quote and spaces are just part of the name
        transaction.Rollback("odd name\"; DROP TABLE x; --");
        transaction.Release("odd name\"; DROP TABLE x; --");

        Assert.Throws<ArgumentNullException>(() => transaction.Save(null!));
        Assert.Throws<ArgumentException>(() => transaction.Save(" "));
        transaction.Rollback();
    }
}
