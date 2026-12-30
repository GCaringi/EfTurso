using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>
/// Transactions that meet another writer (#245): when the refusal is transient, and the transaction that takes the write
/// lock at once. The behavior of a real server is in <see cref="CloudConcurrentWriterTests"/>.
/// </summary>
public class TursoBusyTransactionTests
{
    private const string Exec = """{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[],"affected_row_count":1,"last_insert_rowid":null}}}""";
    private const string Closed = """{"type":"ok","response":{"type":"close"}}""";

    private sealed class FakeServer : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        /// <summary>This statement is refused with <see cref="ErrorCode"/>, the first time only.</summary>
        public string? RefusedSql { get; set; }

        public string ErrorCode { get; init; } = "SQLITE_BUSY";

        /// <summary>Whether the refusal ends the transaction too.</summary>
        public bool LosesTransaction { get; init; }

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var requests = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["requests"]!.AsArray();
            Requests.Add(string.Join(" | ", requests.Select(r => (string?)r!["stmt"]?["sql"] ?? (string)r["type"]!)));
            if (Status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(Status) { Content = new StringContent("unavailable") };
            }

            var refused = false;
            var closed = false;
            var results = new List<string>();
            foreach (var r in requests)
            {
                switch ((string)r!["type"]!)
                {
                    case "execute" when (string)r["stmt"]!["sql"]! == RefusedSql:
                        refused = true;
                        results.Add($$$"""{"type":"error","error":{"message":"database is locked","code":"{{{ErrorCode}}}"}}""");
                        break;
                    case "execute":
                        results.Add(Exec);
                        break;
                    case "get_autocommit":
                        var open = !refused || (RefusedSql != "BEGIN IMMEDIATE" && !LosesTransaction);
                        results.Add($$$"""{"type":"ok","response":{"type":"get_autocommit","is_autocommit":{{{(open ? "false" : "true")}}}}}""");
                        break;
                    default:
                        closed = true;
                        results.Add(Closed);
                        break;
                }
            }

            if (refused)
            {
                RefusedSql = null;
            }

            var baton = closed ? "null" : "\"b\"";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"baton":{{baton}},"results":[{{string.Join(",", results)}}]}""", Encoding.UTF8, "application/json"),
            };
        }
    }

    private static TursoConnection Open(FakeServer server)
    {
        var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(server)));
        connection.Open();
        return connection;
    }

    private static void Run(TursoConnection connection, TursoTransaction? transaction, string sql)
    {
        using var command = new TursoCommand(sql, connection) { Transaction = transaction };
        command.ExecuteNonQuery();
    }

    private static async Task<TursoTransaction> BeginAsync(TursoConnection connection, bool async)
        => async ? await connection.BeginImmediateTransactionAsync() : connection.BeginImmediateTransaction();

    [Theory]
    [InlineData("INSERT 1")] // in the request that carries the BEGIN
    [InlineData("INSERT 2")]
    public void A_statement_refused_while_the_transaction_stays_open_is_transient(string refused)
    {
        var server = new FakeServer { RefusedSql = refused };
        using var connection = Open(server);
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        var error = Assert.Throws<HranaException>(() =>
        {
            Run(connection, transaction, "INSERT 1");
            Run(connection, transaction, "INSERT 2");
        });

        Assert.Equal("SQLITE_BUSY", error.HranaCode);
        Assert.True(error.IsTransient);
        transaction.Rollback();
        Assert.Equal("ROLLBACK | close", server.Requests[^1]);
    }

    // What ran before in the same request may have been saved outside the transaction: running it again could write twice.
    [Fact]
    public void A_statement_refused_after_the_transaction_was_lost_is_permanent()
    {
        using var connection = Open(new FakeServer { RefusedSql = "INSERT 1", LosesTransaction = true });
        using var transaction = (TursoTransaction)connection.BeginTransaction();

        Assert.False(Assert.Throws<HranaException>(() => Run(connection, transaction, "INSERT 1")).IsTransient);
    }

    [Fact]
    public void Outside_a_transaction_a_refusal_is_permanent()
    {
        using var connection = Open(new FakeServer { RefusedSql = "INSERT 1" });

        Assert.False(Assert.Throws<HranaException>(() => Run(connection, null, "INSERT 1")).IsTransient);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_immediate_transaction_takes_the_lock_before_anything_else(bool async)
    {
        var server = new FakeServer();
        using var connection = Open(server);

        var transaction = await BeginAsync(connection, async);
        Assert.Equal(["BEGIN IMMEDIATE | get_autocommit"], server.Requests);
        Assert.Throws<InvalidOperationException>(() => connection.BeginTransaction());
        await Assert.ThrowsAsync<InvalidOperationException>(() => BeginAsync(connection, async));

        Run(connection, transaction, "INSERT 1");
        transaction.Commit();
        Run(connection, null, "INSERT 2");

        Assert.Equal(
            ["BEGIN IMMEDIATE | get_autocommit", "INSERT 1 | get_autocommit", "COMMIT | close", "INSERT 2 | close"],
            server.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_immediate_transaction_without_statements_is_still_ended_on_the_server(bool async)
    {
        var server = new FakeServer();
        using var connection = Open(server);

        await (await BeginAsync(connection, async)).DisposeAsync();

        Assert.Equal(["BEGIN IMMEDIATE | get_autocommit", "ROLLBACK | close"], server.Requests);
    }

    [Theory]
    [InlineData(true, "SQLITE_BUSY", true)]
    [InlineData(false, "SQLITE_BUSY", true)]
    [InlineData(true, "SQLITE_READONLY", false)]
    [InlineData(false, "SQLITE_READONLY", false)]
    public async Task A_refused_lock_leaves_no_transaction_and_a_usable_connection(bool async, string code, bool transient)
    {
        var server = new FakeServer { RefusedSql = "BEGIN IMMEDIATE", ErrorCode = code };
        using var connection = Open(server);

        var error = await Assert.ThrowsAsync<HranaException>(() => BeginAsync(connection, async));
        Assert.Equal((code, transient), (error.HranaCode, error.IsTransient));

        Run(connection, null, "INSERT 1"); // needs no transaction, and closes the stream
        Assert.Equal("INSERT 1 | close", server.Requests[^1]);
        (await BeginAsync(connection, async)).Commit();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_server_error_while_taking_the_lock_leaves_a_usable_connection(bool async)
    {
        var server = new FakeServer { Status = HttpStatusCode.ServiceUnavailable };
        using var connection = Open(server);
        Assert.True((await Assert.ThrowsAsync<HranaException>(() => BeginAsync(connection, async))).IsTransient);

        server.Status = HttpStatusCode.OK;
        Run(connection, null, "INSERT 1");
        (await BeginAsync(connection, async)).Commit();
    }

    [Fact]
    public void An_immediate_transaction_needs_an_open_connection()
    {
        using var connection = new TursoConnection("Server=https://db.example");
        Assert.Throws<InvalidOperationException>(() => connection.BeginImmediateTransaction());
    }
}
