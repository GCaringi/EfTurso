using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Data.Tests;

/// <summary>
/// A response without a baton means that the server closed the stream. Inside a transaction the transaction is gone
/// with it, so nothing more may run: the next request would open a new stream, in autocommit mode (#160). The truly
/// synchronous path has its own test in <see cref="TursoSyncPathTests" />.
/// </summary>
public class TursoLostStreamTests
{
    private const string StepResult = "{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}";
    private const string Exec = "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":" + StepResult + "}}";
    private const string Closed = "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}";

    /// <summary>A server that closes the stream (null baton) with the answer to the chosen request.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        // The answer to this request (1-based) carries no baton.
        public int LosesStreamAt { get; init; }

        // This statement fails with SQLITE_CONSTRAINT.
        public string? FailingSql { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Answer(await request.Content!.ReadAsStringAsync(cancellationToken));

        private HttpResponseMessage Answer(string json)
        {
            var requests = JsonNode.Parse(json)!["requests"]!.AsArray();
            var results = requests.Select(r => r!["type"]!.GetValue<string>() switch
            {
                "execute" => Sql(r) == FailingSql ? Error(Sql(r)) : Exec,
                "batch" => Batch(r["batch"]!["steps"]!.AsArray()),
                _ => Closed,
            });
            Requests.Add(string.Join(" | ", requests.Select(r => r!["stmt"] is null ? r["type"]!.GetValue<string>() : Sql(r))));

            var closes = requests.Any(r => r!["type"]!.GetValue<string>() == "close");
            var baton = closes || Requests.Count == LosesStreamAt ? "null" : $"\"b{Requests.Count}\"";
            var body = $"{{\"baton\":{baton},\"base_url\":null,\"results\":[{string.Join(",", results)}]}}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        private static string Sql(JsonNode request) => request["stmt"]!["sql"]!.GetValue<string>();

        private static string Error(string sql)
            => $"{{\"type\":\"error\",\"error\":{{\"message\":\"{sql} failed\",\"code\":\"SQLITE_CONSTRAINT\"}}}}";

        // The first step fails when the batch contains the failing statement; the others are skipped.
        private string Batch(JsonArray steps)
        {
            var fails = steps.Any(s => Sql(s!) == FailingSql);
            var ok = string.Join(",", steps.Select(_ => fails ? "null" : StepResult));
            var errors = string.Join(",", steps.Select((_, i) => fails && i == 0 ? "{\"message\":\"step failed\",\"code\":\"SQLITE_CONSTRAINT\"}" : "null"));
            return $"{{\"type\":\"ok\",\"response\":{{\"type\":\"batch\",\"result\":{{\"step_results\":[{ok}],\"step_errors\":[{errors}]}}}}}}";
        }
    }

    private static TursoConnection Open(FakeServer server)
    {
        var connection = new TursoConnection("Server=https://db.example", new HttpClient(server));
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
        Assert.Equal(["BEGIN | INSERT 1", "INSERT 2 | close"], server.Requests);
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
    public void A_COMMIT_that_fails_and_closes_the_stream_can_still_be_rolled_back()
    {
        var server = new FakeServer { LosesStreamAt = 2, FailingSql = "COMMIT" };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        Run(connection, transaction, "INSERT 1");

        var ex = Assert.Throws<HranaException>(transaction.Commit);
        Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);

        transaction.Rollback(); // the server has nothing left to undo: no request on a new stream
        Assert.Equal(["BEGIN | INSERT 1", "COMMIT"], server.Requests);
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
