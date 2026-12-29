using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>
/// The base_url of a response is the address for the next requests of the same stream (#144): a server behind a load
/// balancer uses it to keep a transaction on the instance that holds it.
/// </summary>
public class TursoStreamBaseUrlTests
{
    private const string Configured = "https://db.example/v3/pipeline";
    private const string Replica = "https://replica-1.example/v3/pipeline";

    /// <summary>Answers like a server that keeps the stream open until a close, with a chosen base_url.</summary>
    private sealed class FakeServer(params string[] baseUrls) : HttpMessageHandler
    {
        // "<address> <statements>" of each request.
        public List<string> Requests { get; } = [];

        public List<string?> Tokens { get; } = [];

        // This request (1-based) fails on the network.
        public int FailsAt { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var requests = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["requests"]!.AsArray();
            var types = requests.Select(r => r!["type"]!.GetValue<string>()).ToList();
            var names = requests.Where(r => r!["type"]!.GetValue<string>() != "get_autocommit")
                .Select(r => r!["stmt"]?["sql"]?.GetValue<string>() ?? r["type"]!.GetValue<string>());
            Requests.Add(request.RequestUri + " " + string.Join(" | ", names));
            Tokens.Add(request.Headers.Authorization?.ToString());
            if (Requests.Count == FailsAt)
            {
                throw new HttpRequestException("network down");
            }

            var results = types.Select(t => t switch
            {
                "execute" => "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}}}",
                "get_autocommit" => "{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":false}}",
                _ => "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}",
            });
            var baton = types.Contains("close") ? "null" : $"\"b{Requests.Count}\"";

            // The JSON of the base_url of this answer; null after the last one.
            var baseUrl = Requests.Count <= baseUrls.Length ? baseUrls[Requests.Count - 1] : "null";
            var body = $"{{\"baton\":{baton},\"base_url\":{baseUrl},\"results\":[{string.Join(",", results)}]}}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static TursoConnection Open(FakeServer server, string url = "https://db.example")
    {
        var connection = new TursoConnection($"Server={url};Token=secret", new HttpClient(new NewStreamHandler(server)));
        connection.Open();
        return connection;
    }

    private static async Task RunAsync(TursoConnection connection, TursoTransaction? transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task The_requests_of_a_transaction_follow_the_base_url_and_a_new_stream_does_not()
    {
        // The second answer has no base_url: the client keeps the address of the previous request.
        var server = new FakeServer("\"https://replica-1.example\"");
        await using var connection = Open(server);
        await using (var transaction = (TursoTransaction)await connection.BeginTransactionAsync())
        {
            await RunAsync(connection, transaction, "INSERT 1");
            await RunAsync(connection, transaction, "INSERT 2");
            await transaction.CommitAsync();
        }

        await RunAsync(connection, null, "SELECT 1"); // still on the stream of the transaction, which it closes
        await RunAsync(connection, null, "SELECT 2");

        Assert.Equal(
            [
                Configured + " BEGIN | INSERT 1",
                Replica + " INSERT 2",
                Replica + " COMMIT",
                Replica + " SELECT 1 | close",
                Configured + " SELECT 2 | close",
            ],
            server.Requests);
        Assert.All(server.Tokens, token => Assert.Equal("Bearer secret", token));
    }

    [Theory]
    [InlineData("https://replica-1.example/", "https://replica-1.example/v3/pipeline")]
    [InlineData("https://replica-1.example:8443/db/one", "https://replica-1.example:8443/db/one/v3/pipeline")]
    [InlineData("libsql://replica-1.example", "https://replica-1.example/v3/pipeline")]
    [InlineData("turso://replica-1.example", "https://replica-1.example/v3/pipeline")]
    public async Task The_pipeline_path_is_added_to_the_base_url(string baseUrl, string expected)
    {
        var server = new FakeServer($"\"{baseUrl}\"");
        await using var connection = Open(server);
        await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();
        await RunAsync(connection, transaction, "INSERT 1");
        await RunAsync(connection, transaction, "INSERT 2");

        Assert.Equal(expected + " INSERT 2", server.Requests[1]);
    }

    [Fact]
    public async Task A_server_can_move_the_stream_again()
    {
        var server = new FakeServer("\"https://replica-1.example\"", "\"https://replica-2.example\"");
        await using var connection = Open(server);
        await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();
        await RunAsync(connection, transaction, "INSERT 1");
        await RunAsync(connection, transaction, "INSERT 2");
        await RunAsync(connection, transaction, "INSERT 3");

        Assert.Equal("https://replica-2.example/v3/pipeline INSERT 3", server.Requests[2]);
    }

    [Fact]
    public async Task After_a_failure_a_new_stream_starts_from_the_configured_server()
    {
        var server = new FakeServer("\"https://replica-1.example\"") { FailsAt = 2 };
        await using var connection = Open(server);
        await using (var transaction = (TursoTransaction)await connection.BeginTransactionAsync())
        {
            await RunAsync(connection, transaction, "INSERT 1");
            await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(connection, transaction, "INSERT 2"));
            await transaction.RollbackAsync();
        }

        await using var second = (TursoTransaction)await connection.BeginTransactionAsync();
        await RunAsync(connection, second, "INSERT 3");
        await RunAsync(connection, second, "INSERT 4"); // this stream got no base_url

        Assert.Equal([Configured + " BEGIN | INSERT 3", Configured + " INSERT 4"], server.Requests[^2..]);
    }

    [Fact]
    public async Task Closing_the_connection_closes_the_stream_where_it_is()
    {
        var server = new FakeServer("\"https://replica-1.example\"");
        var connection = Open(server);
        await using (var transaction = (TursoTransaction)await connection.BeginTransactionAsync())
        {
            await RunAsync(connection, transaction, "INSERT 1");
            await transaction.CommitAsync();
        }

        connection.Close();

        Assert.Equal(Replica + " close", server.Requests[^1]);
    }

    [Theory]
    [InlineData("\"http://replica-1.example\"")] // the token would travel in clear text
    [InlineData("\"http://localhost:8080\"")] // allowed as a server, but not from an https connection
    [InlineData("\"ftp://replica-1.example\"")]
    [InlineData("\"https://user:pass@replica-1.example\"")]
    [InlineData("\"/relative\"")]
    [InlineData("\"\"")]
    [InlineData("42")]
    public async Task A_base_url_that_cannot_be_used_stops_the_transaction(string baseUrl)
    {
        var server = new FakeServer(baseUrl);
        await using var connection = Open(server);
        await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();

        var ex = await Assert.ThrowsAsync<HranaException>(() => RunAsync(connection, transaction, "INSERT 1"));
        Assert.Contains("base_url", ex.Message, StringComparison.Ordinal);
        Assert.False(ex.IsTransient);

        // Nothing else is sent, neither there nor to the configured server.
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(connection, transaction, "INSERT 2"));
        await transaction.RollbackAsync();
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task An_unusable_base_url_does_not_turn_a_COMMIT_that_worked_into_an_error()
    {
        var server = new FakeServer("null", "\"http://replica-1.example\"");
        await using var connection = Open(server);
        await using (var transaction = (TursoTransaction)await connection.BeginTransactionAsync())
        {
            await RunAsync(connection, transaction, "INSERT 1");
            await transaction.CommitAsync();
        }

        await RunAsync(connection, null, "SELECT 1");

        Assert.Equal(Configured + " SELECT 1 | close", server.Requests[^1]);
    }

    [Fact]
    public async Task Outside_a_transaction_the_base_url_is_ignored()
    {
        // The stream is closed by the same request, so there is no next one to send elsewhere.
        var server = new FakeServer("\"https://replica-1.example\"", "\"http://replica-1.example\"");
        await using var connection = Open(server);

        await RunAsync(connection, null, "SELECT 1");
        await RunAsync(connection, null, "SELECT 2");
        await RunAsync(connection, null, "SELECT 3");

        Assert.All(server.Requests, r => Assert.StartsWith(Configured, r, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_local_server_on_http_can_move_the_stream_to_another_loopback_address()
    {
        var server = new FakeServer("\"http://127.0.0.1:8081\"");
        await using var connection = Open(server, "http://localhost:8080");
        await using var transaction = (TursoTransaction)await connection.BeginTransactionAsync();
        await RunAsync(connection, transaction, "INSERT 1");
        await RunAsync(connection, transaction, "INSERT 2");

        Assert.Equal("http://127.0.0.1:8081/v3/pipeline INSERT 2", server.Requests[1]);
    }
}
