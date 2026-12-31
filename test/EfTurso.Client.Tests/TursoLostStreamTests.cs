using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>
/// A response without a baton means that the server closed the stream. Inside a transaction the transaction is gone
/// with it, so nothing more may run: the next request would open a new stream, in autocommit mode (#160). The same
/// holds when the stream is alive but the server answers that no transaction is open on it (#149). The truly
/// synchronous path has its own tests in <see cref="TursoSyncPathTests" />.
/// </summary>
public class TursoLostStreamTests
{
    private const string StepResult = "{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}";
    private const string Exec = "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":" + StepResult + "}}";
    private const string Closed = "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}";

    /// <summary>A server that loses the transaction with the answer to the chosen request, in one of several ways.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        // The answer to this request (1-based) carries no baton.
        public int LosesStreamAt { get; init; }

        // From this request (1-based) on the stream is alive, with a baton, but no transaction is open on it.
        public int AutocommitFrom { get; init; } = int.MaxValue;

        // The whole answer to get_autocommit, instead of one that follows AutocommitFrom. Empty for no answer at all.
        public string? AutocommitAnswer { get; init; }

        // This statement fails with ErrorCode.
        public string? FailingSql { get; init; }

        public string ErrorCode { get; init; } = "SQLITE_CONSTRAINT";

        // This request (1-based) is answered with a 404, as Turso Cloud does for a stream it no longer knows.
        public int NotFoundAt { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Answer(await request.Content!.ReadAsStringAsync(cancellationToken));

        private HttpResponseMessage Answer(string json)
        {
            var requests = JsonNode.Parse(json)!["requests"]!.AsArray();
            var number = Requests.Count + 1;
            var results = requests.Select(r => r!["type"]!.GetValue<string>() switch
            {
                "execute" => Sql(r) == FailingSql ? Error(Sql(r)) : Exec,
                "batch" => Batch(r["batch"]!["steps"]!.AsArray()),
                "get_autocommit" => AutocommitAnswer ?? Autocommit(number >= AutocommitFrom ? "true" : "false"),
                _ => Closed,
            }).Where(r => r.Length > 0).ToList();
            Requests.Add(string.Join(" | ", requests.Select(r => r!["stmt"] is null ? r["type"]!.GetValue<string>() : Sql(r))));

            if (Requests.Count == NotFoundAt)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"stream not found: 1:2\"}") };
            }

            var closes = requests.Any(r => r!["type"]!.GetValue<string>() == "close");
            var baton = closes || Requests.Count == LosesStreamAt ? "null" : $"\"b{Requests.Count}\"";
            var body = $"{{\"baton\":{baton},\"base_url\":null,\"results\":[{string.Join(",", results)}]}}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        public static string Autocommit(string value)
            => $"{{\"type\":\"ok\",\"response\":{{\"type\":\"get_autocommit\",\"is_autocommit\":{value}}}}}";

        private static string Sql(JsonNode request) => request["stmt"]!["sql"]!.GetValue<string>();

        private string Error(string sql)
            => $"{{\"type\":\"error\",\"error\":{{\"message\":\"{sql} failed\",\"code\":\"{ErrorCode}\"}}}}";

        // The first step fails when the batch contains the failing statement; the others are skipped.
        private string Batch(JsonArray steps)
        {
            var fails = steps.Any(s => Sql(s!) == FailingSql);
            var ok = string.Join(",", steps.Select(_ => fails ? "null" : StepResult));
            var errors = string.Join(",", steps.Select((_, i) => fails && i == 0 ? $"{{\"message\":\"step failed\",\"code\":\"{ErrorCode}\"}}" : "null"));
            return $"{{\"type\":\"ok\",\"response\":{{\"type\":\"batch\",\"result\":{{\"step_results\":[{ok}],\"step_errors\":[{errors}]}}}}}}";
        }
    }

    private static TursoConnection Open(FakeServer server)
    {
        var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(server)));
        connection.Open();
        return connection;
    }

    private static TursoCommand Command(TursoConnection connection, TursoTransaction? transaction, string sql)
    {
        var command = (TursoCommand)connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Run(TursoConnection connection, TursoTransaction? transaction, string sql)
    {
        using var command = Command(connection, transaction, sql);
        command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData(1)] // the request that carries the BEGIN
    [InlineData(2)] // in the middle
    public void A_stream_closed_inside_a_transaction_is_reported_and_nothing_more_runs(int losesStreamAt)
    {
        var server = new FakeServer { LosesStreamAt = losesStreamAt };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        for (var i = 1; i < losesStreamAt; i++)
        {
            Run(connection, transaction, "INSERT " + i);
        }

        var ex = Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT lost"));
        Assert.Contains("closed the stream", ex.Message, StringComparison.Ordinal);

        // Neither another statement nor a COMMIT reaches the server: both would run outside the transaction.
        Assert.Throws<InvalidOperationException>(() => Run(connection, transaction, "INSERT after"));
        Assert.Throws<InvalidOperationException>(transaction.Commit);
        Assert.Equal(losesStreamAt, server.Requests.Count);
    }

    [Fact]
    public async Task The_async_path_reports_it_too()
    {
        var server = new FakeServer { LosesStreamAt = 2 };
        await using var connection = Open(server);
        await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();
        await using var first = Command(connection, transaction, "INSERT 1");
        await using var second = Command(connection, transaction, "INSERT 2");
        await first.ExecuteNonQueryAsync();

        await Assert.ThrowsAsync<HranaException>(() => second.ExecuteNonQueryAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.ExecuteNonQueryAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CommitAsync());
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public void Rolling_back_a_lost_transaction_needs_no_request_and_the_connection_works_again()
    {
        var server = new FakeServer { LosesStreamAt = 1 };
        using var connection = Open(server);
        var transaction = (TursoTransaction)connection.BeginTransaction();
        Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT 1"));

        transaction.Rollback();
        Assert.Null(connection.CurrentTransaction);

        Run(connection, null, "INSERT 2");
        Assert.Equal(["BEGIN | INSERT 1 | get_autocommit", "INSERT 2 | close"], server.Requests);
    }

    [Fact]
    public void Disposing_a_lost_transaction_needs_no_request_either()
    {
        var server = new FakeServer { LosesStreamAt = 1 };
        using var connection = Open(server);
        var transaction = (TursoTransaction)connection.BeginTransaction();
        Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT 1"));

        transaction.Dispose();

        Assert.Null(transaction.DisposeRollbackFailure);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_COMMIT_or_ROLLBACK_may_close_the_stream(bool commit)
    {
        var server = new FakeServer { LosesStreamAt = 2 };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        Run(connection, transaction, "INSERT 1");

        if (commit)
        {
            transaction.Commit();
        }
        else
        {
            transaction.Rollback();
        }

        Run(connection, null, "INSERT 2");
        Assert.Equal("INSERT 2 | close", server.Requests[^1]);
    }

    [Fact]
    public void A_COMMIT_that_fails_ends_the_transaction_and_can_still_be_rolled_back()
    {
        var server = new FakeServer { FailingSql = "COMMIT" };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        Run(connection, transaction, "INSERT 1");

        var ex = Assert.Throws<HranaException>(transaction.Commit);
        Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);
        Assert.Throws<InvalidOperationException>(transaction.Commit);

        transaction.Rollback(); // the server has nothing left to undo: no request on a new stream
        Assert.Equal(["BEGIN | INSERT 1 | get_autocommit", "COMMIT | close"], server.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_ROLLBACK_that_fails_on_dispose_leaves_the_connection_usable(bool async)
    {
        var server = new FakeServer { FailingSql = "ROLLBACK" };
        using var connection = Open(server);
        var transaction = (TursoTransaction)connection.BeginTransaction();
        Run(connection, transaction, "INSERT 1");

        if (async)
        {
            await transaction.DisposeAsync();
        }
        else
        {
            transaction.Dispose();
        }

        Assert.IsType<HranaException>(transaction.DisposeRollbackFailure);
        Run(connection, null, "INSERT 2");
        Assert.Equal(["ROLLBACK | close", "INSERT 2 | close"], server.Requests[^2..]);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task The_end_of_a_transaction_closes_its_stream_in_the_same_request(bool commit, bool async)
    {
        var server = new FakeServer();
        var connection = Open(server);
        var transaction = (TursoTransaction)connection.BeginTransaction();
        Run(connection, transaction, "INSERT 1");

        var end = (commit, async) switch
        {
            (true, true) => transaction.CommitAsync(),
            (true, false) => Task.Run(transaction.Commit),
            (false, true) => transaction.RollbackAsync(),
            (false, false) => Task.Run(transaction.Rollback),
        };
        await end;
        await transaction.DisposeAsync();
        await connection.DisposeAsync();

        // Closing the connection has nothing left to close.
        Assert.Equal(["BEGIN | INSERT 1 | get_autocommit", (commit ? "COMMIT" : "ROLLBACK") + " | close"], server.Requests);
    }

    [TursoFact]
    public void A_COMMIT_refused_by_the_server_saves_nothing_and_the_connection_goes_on()
    {
        var id = Guid.NewGuid().ToString("N");
        var (parent, child) = ("cfp_" + id, "cfc_" + id);
        using var connection = new TursoConnection(TursoTestTarget.ClientConnectionString);
        connection.Open();
        Run(connection, null, $"CREATE TABLE {parent} (id INTEGER PRIMARY KEY)");
        Run(connection, null, $"CREATE TABLE {child} (id INTEGER PRIMARY KEY, p INTEGER REFERENCES {parent}(id) DEFERRABLE INITIALLY DEFERRED)");
        try
        {
            using (var transaction = (TursoTransaction)connection.BeginTransaction())
            {
                Run(connection, transaction, $"INSERT INTO {child} VALUES (1, 99)"); // checked by the COMMIT
                var error = Assert.Throws<HranaException>(transaction.Commit);
                Assert.Contains("FOREIGN KEY", error.Message, StringComparison.OrdinalIgnoreCase);
                transaction.Rollback();
            }

            using (var transaction = (TursoTransaction)connection.BeginTransaction())
            {
                Run(connection, transaction, $"INSERT INTO {child} VALUES (2, 1)");
                Run(connection, transaction, $"INSERT INTO {parent} VALUES (1)");
                transaction.Commit();
            }

            using var ids = Command(connection, null, $"SELECT group_concat(id) FROM {child}");
            Assert.Equal("2", ids.ExecuteScalar()?.ToString());
        }
        finally
        {
            Run(connection, null, $"DROP TABLE {child}");
            Run(connection, null, $"DROP TABLE {parent}");
        }
    }

    [Theory]
    [InlineData("INSERT 1")]
    [InlineData("BEGIN")]
    public void The_error_of_the_server_is_reported_first_and_the_transaction_cannot_go_on(string failingSql)
    {
        var server = new FakeServer { LosesStreamAt = 1, FailingSql = failingSql };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        var ex = Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT 1"));
        Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);

        Assert.Throws<InvalidOperationException>(() => Run(connection, transaction, "INSERT 2"));
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("INSERT 2")]
    public void A_batch_reports_it_too(string? failingSql)
    {
        var server = new FakeServer { LosesStreamAt = 1, FailingSql = failingSql };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        using var batch = connection.CreateBatch();
        batch.Transaction = transaction;
        batch.BatchCommands.Add(new TursoBatchCommand("INSERT 1"));
        batch.BatchCommands.Add(new TursoBatchCommand("INSERT 2"));

        var ex = Assert.Throws<HranaException>(() => batch.ExecuteNonQuery());
        Assert.Equal(failingSql is null ? null : "SQLITE_CONSTRAINT", ex.HranaCode);
        Assert.Throws<InvalidOperationException>(() => Run(connection, transaction, "INSERT 3"));
    }

    // The two answers of Turso Cloud to a transaction left idle for more than 10 seconds (#162): the server has rolled
    // it back, so running it again from the start is safe. The COMMIT can be the statement that finds out.
    [Theory]
    [InlineData("INSERT 2", false)]
    [InlineData("INSERT 2", true)]
    [InlineData("COMMIT", false)]
    [InlineData("COMMIT", true)]
    public async Task A_transaction_rolled_back_for_inactivity_is_transient(string sql, bool notFound)
    {
        var server = notFound
            ? new FakeServer { NotFoundAt = 2 }
            : new FakeServer { LosesStreamAt = 2, FailingSql = sql, ErrorCode = "SQLITE_BUSY" };
        await using var connection = Open(server);
        await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();
        Run(connection, transaction, "INSERT 1");

        var ex = await Assert.ThrowsAsync<HranaException>(async () =>
        {
            if (sql == "COMMIT")
            {
                await transaction.CommitAsync();
            }
            else
            {
                await using var command = Command(connection, transaction, sql);
                await command.ExecuteNonQueryAsync();
            }
        });

        Assert.True(ex.IsTransient);
        Assert.Equal(notFound ? 404 : null, ex.StatusCode);
        Assert.Equal(notFound ? null : "SQLITE_BUSY", ex.HranaCode);

        // The rest of the transaction still cannot run, and the rollback needs no request.
        Assert.Throws<InvalidOperationException>(() => Run(connection, transaction, "INSERT 3"));
        await transaction.RollbackAsync();
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_batch_in_a_transaction_rolled_back_for_inactivity_is_transient_too(bool notFound)
    {
        var server = notFound
            ? new FakeServer { NotFoundAt = 2 }
            : new FakeServer { LosesStreamAt = 2, FailingSql = "INSERT 2", ErrorCode = "SQLITE_BUSY" };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        Run(connection, transaction, "INSERT 1");
        using var batch = connection.CreateBatch();
        batch.Transaction = transaction;
        batch.BatchCommands.Add(new TursoBatchCommand("INSERT 2"));

        Assert.True(Assert.Throws<HranaException>(() => batch.ExecuteNonQuery()).IsTransient);
    }

    [Theory]
    [InlineData("SQLITE_CONSTRAINT", 2, 2)] // the stream is lost, but a retry would fail on the constraint again
    [InlineData("SQLITE_BUSY", 1, 1)] // the first request: no transaction was open yet
    public void Other_errors_inside_a_transaction_stay_permanent(string code, int losesStreamAt, int failingRequest)
    {
        var server = new FakeServer { LosesStreamAt = losesStreamAt, FailingSql = "INSERT " + failingRequest, ErrorCode = code };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        for (var i = 1; i < failingRequest; i++)
        {
            Run(connection, transaction, "INSERT " + i);
        }

        Assert.False(Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT " + failingRequest)).IsTransient);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)] // the request that carries the BEGIN: a 404 there means that there is no such database
    public void The_same_errors_without_an_open_transaction_stay_permanent(bool notFound, bool firstOfTransaction)
    {
        var server = notFound ? new FakeServer { NotFoundAt = 1 } : new FakeServer { FailingSql = "INSERT 1", ErrorCode = "SQLITE_BUSY" };
        using var connection = Open(server);
        using var transaction = firstOfTransaction ? (TursoTransaction)connection.BeginTransaction() : null;

        Assert.False(Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT 1")).IsTransient);
    }

    [Theory]
    [InlineData(1)] // the request that carries the BEGIN
    [InlineData(2)] // in the middle
    public async Task A_transaction_gone_from_a_live_stream_is_reported_and_nothing_more_runs(int autocommitFrom)
    {
        var server = new FakeServer { AutocommitFrom = autocommitFrom };
        await using var connection = Open(server);
        await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();
        for (var i = 1; i < autocommitFrom; i++)
        {
            Run(connection, transaction, "INSERT " + i);
        }

        await using var command = Command(connection, transaction, "INSERT lost");
        var ex = await Assert.ThrowsAsync<HranaException>(() => command.ExecuteNonQueryAsync());
        Assert.Contains("no longer has the transaction open", ex.Message, StringComparison.Ordinal);

        // The statement may have been saved outside the transaction: running everything again is not safe.
        Assert.False(ex.IsTransient);

        await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteNonQueryAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.CommitAsync());
        Assert.Equal(autocommitFrom, server.Requests.Count);

        // The rollback needs no request, and the connection works again, on a new stream.
        await transaction.RollbackAsync();
        Run(connection, null, "INSERT after");
        Assert.Equal("INSERT after | close", server.Requests[^1]);
    }

    [Fact]
    public void An_error_that_rolled_the_transaction_back_is_reported_first()
    {
        // What INSERT OR ROLLBACK does on a conflict: the stream goes on, without the transaction.
        var server = new FakeServer { AutocommitFrom = 2, FailingSql = "INSERT 2" };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        Run(connection, transaction, "INSERT 1");

        var ex = Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT 2"));
        Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);
        Assert.Throws<InvalidOperationException>(() => Run(connection, transaction, "INSERT 3"));
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public void An_error_that_leaves_the_transaction_open_does_not_stop_it()
    {
        var server = new FakeServer { FailingSql = "INSERT 2" };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        Run(connection, transaction, "INSERT 1");
        Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT 2"));

        Run(connection, transaction, "INSERT 3");
        transaction.Commit();

        Assert.Equal(["INSERT 3 | get_autocommit", "COMMIT | close"], server.Requests[^2..]);
    }

    [Fact]
    public void A_batch_reports_a_transaction_gone_from_a_live_stream_too()
    {
        var server = new FakeServer { AutocommitFrom = 1 };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        using var batch = connection.CreateBatch();
        batch.Transaction = transaction;
        batch.BatchCommands.Add(new TursoBatchCommand("INSERT 1"));

        Assert.Contains("no longer has the transaction open", Assert.Throws<HranaException>(() => batch.ExecuteNonQuery()).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => Run(connection, transaction, "INSERT 2"));
    }

    [Theory]
    [InlineData("")] // no answer
    [InlineData("{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\"}}")]
    [InlineData("{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":null}}")]
    [InlineData("{\"type\":\"error\",\"error\":{\"message\":\"it failed\"}}")]
    public void An_answer_that_does_not_confirm_the_transaction_stops_it(string answer)
    {
        var server = new FakeServer { AutocommitAnswer = answer };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT 1"));
        Assert.Throws<InvalidOperationException>(() => Run(connection, transaction, "INSERT 2"));
        Assert.Single(server.Requests);
    }

    [Fact]
    public void Outside_a_transaction_a_null_baton_is_normal()
    {
        var server = new FakeServer();
        using var connection = Open(server);

        Run(connection, null, "INSERT 1");
        Run(connection, null, "INSERT 2");

        Assert.Equal(["INSERT 1 | close", "INSERT 2 | close"], server.Requests);
    }
}
