using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>The BEGIN of a transaction travels with its first statement instead of costing a round trip (#43).</summary>
public class TursoDeferredBeginTests
{
    private const string Exec =
        "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}}}";

    private const string Closed = "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}";

    // The answer to the get_autocommit that ends every request of a transaction (#149): the transaction is open.
    private const string InTransaction = "{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":false}}";

    private const string Failed =
        "{\"type\":\"error\",\"error\":{\"message\":\"cannot start a transaction\",\"code\":\"SQLITE_BUSY\"}}";

    /// <summary>A server that answers every request in a pipeline with the right kind of result.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public List<JsonNode> Requests { get; } = [];

        // Answers this request number with an HTTP error (1-based), if set.
        public int? FailRequest { get; set; }

        // Makes the BEGIN fail inside the pipeline.
        public bool BeginFails { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            Requests.Add(body);
            if (FailRequest == Requests.Count)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") };
            }

            var results = new List<string>();
            var closes = false;
            foreach (var r in body["requests"]!.AsArray())
            {
                switch (r!["type"]!.GetValue<string>())
                {
                    case "execute":
                        var sql = r["stmt"]!["sql"]!.GetValue<string>();
                        results.Add(BeginFails && sql == "BEGIN" ? Failed : Exec);
                        break;
                    case "batch":
                        var steps = r["batch"]!["steps"]!.AsArray().Count;
                        var ok = string.Join(",", Enumerable.Repeat("{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}", steps));
                        var none = string.Join(",", Enumerable.Repeat("null", steps));
                        results.Add("{\"type\":\"ok\",\"response\":{\"type\":\"batch\",\"result\":{\"step_results\":[" + ok + "],\"step_errors\":[" + none + "]}}}");
                        break;
                    case "get_autocommit":
                        results.Add(InTransaction);
                        break;
                    case "close":
                        results.Add(Closed);
                        closes = true;
                        break;
                }
            }

            var baton = closes ? "null" : "\"b" + Requests.Count + "\"";
            var json = "{\"baton\":" + baton + ",\"results\":[" + string.Join(",", results) + "]}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static (TursoConnection Connection, FakeServer Server) Open()
    {
        var server = new FakeServer();
        var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(server)));
        connection.Open();
        return (connection, server);
    }

    private static string?[] Sql(JsonNode request)
        => request["requests"]!.AsArray().Select(r => r!["type"]!.GetValue<string>() == "execute" ? r["stmt"]!["sql"]!.GetValue<string>() : r["type"]!.GetValue<string>()).ToArray();

    private static void Insert(TursoConnection connection, TursoTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO t VALUES (1)";
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Beginning_a_transaction_sends_nothing_and_the_first_statement_carries_the_BEGIN()
    {
        var (connection, server) = Open();
        using var _ = connection;

        using var transaction = (TursoTransaction)connection.BeginTransaction();
        Assert.Empty(server.Requests);

        Insert(connection, transaction);

        var request = Assert.Single(server.Requests);
        Assert.Equal(["BEGIN", "INSERT INTO t VALUES (1)", "get_autocommit"], Sql(request)); // and no close: the stream stays open
        Assert.Null(request["baton"]);
    }

    [Fact]
    public void Later_statements_reuse_the_stream_and_the_commit_is_one_request()
    {
        var (connection, server) = Open();
        using var _ = connection;

        using var transaction = (TursoTransaction)connection.BeginTransaction();
        Insert(connection, transaction);
        Insert(connection, transaction);
        transaction.Commit();

        Assert.Equal(3, server.Requests.Count);
        Assert.Equal(["INSERT INTO t VALUES (1)", "get_autocommit"], Sql(server.Requests[1]));
        Assert.Equal("b1", server.Requests[1]["baton"]!.GetValue<string>());
        Assert.Equal(["COMMIT", "close"], Sql(server.Requests[2]));
    }

    [Fact]
    public async Task A_transaction_without_statements_costs_no_request_to_commit_roll_back_or_dispose()
    {
        var (connection, server) = Open();
        using var _ = connection;

        connection.BeginTransaction().Commit();
        connection.BeginTransaction().Rollback();
        connection.BeginTransaction().Dispose();
        await (await connection.BeginTransactionAsync()).CommitAsync();

        Assert.Empty(server.Requests);
        Assert.Null(connection.CurrentTransaction); // each one finished
    }

    [Fact]
    public void A_transaction_with_a_statement_still_rolls_back_on_dispose()
    {
        var (connection, server) = Open();
        using var _ = connection;

        var transaction = (TursoTransaction)connection.BeginTransaction();
        Insert(connection, transaction);
        transaction.Dispose();

        Assert.Equal(["ROLLBACK", "close"], Sql(server.Requests[^1]));
    }

    [Fact]
    public void A_batch_in_a_transaction_carries_the_BEGIN_too()
    {
        var (connection, server) = Open();
        using var _ = connection;
        using var transaction = (TursoTransaction)connection.BeginTransaction();
        using var batch = connection.CreateBatch();
        batch.Transaction = transaction;
        batch.BatchCommands.Add(new TursoBatchCommand("INSERT INTO t VALUES (1)"));
        batch.BatchCommands.Add(new TursoBatchCommand("INSERT INTO t VALUES (2)"));

        Assert.Equal(2, batch.ExecuteNonQuery());

        Assert.Equal(["BEGIN", "batch", "get_autocommit"], Sql(Assert.Single(server.Requests)));
    }

    [Fact]
    public void A_request_that_fails_on_the_network_leaves_the_BEGIN_to_be_sent_again()
    {
        var (connection, server) = Open();
        using var _ = connection;
        server.FailRequest = 1;
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        Assert.ThrowsAny<Exception>(() => Insert(connection, transaction));
        Insert(connection, transaction); // the first request never reached a stream: it starts the transaction again

        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(["BEGIN", "INSERT INTO t VALUES (1)", "get_autocommit"], Sql(server.Requests[1]));
    }

    [Fact]
    public void A_BEGIN_that_fails_is_reported_and_the_transaction_cannot_go_on()
    {
        var (connection, server) = Open();
        using var _ = connection;
        server.BeginFails = true;
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        var ex = Assert.Throws<HranaException>(() => Insert(connection, transaction));
        Assert.Contains("cannot start a transaction", ex.Message, StringComparison.Ordinal);

        // Nothing more runs in a transaction that does not exist; rolling back finishes it without a request.
        Assert.Throws<InvalidOperationException>(() => Insert(connection, transaction));
        var before = server.Requests.Count;
        transaction.Rollback();
        Assert.Equal(before, server.Requests.Count);
        Assert.Null(connection.CurrentTransaction);
    }

    [Fact]
    public void After_the_transaction_statements_close_their_stream_again()
    {
        var (connection, server) = Open();
        using var _ = connection;
        using (var transaction = (TursoTransaction)connection.BeginTransaction())
        {
            Insert(connection, transaction);
            transaction.Commit();
        }

        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO t VALUES (9)";
        command.ExecuteNonQuery();

        Assert.Equal(["INSERT INTO t VALUES (9)", "close"], Sql(server.Requests[^1]));
    }
}
