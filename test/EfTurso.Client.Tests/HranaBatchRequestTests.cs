using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>
/// The Hrana <c>batch</c> request behind <see cref="TursoBatch" /> (#113): one HTTP request for N statements, each step
/// conditioned on the previous one, and a strict reading of <c>step_results</c> / <c>step_errors</c>.
/// </summary>
public class HranaBatchRequestTests
{
    private const string StepOk = """{"cols":[],"rows":[],"affected_row_count":1,"last_insert_rowid":null}""";
    private const string StepRows = """{"cols":[{"name":"c","decltype":null}],"rows":[[{"type":"integer","value":"7"}]],"affected_row_count":0,"last_insert_rowid":null}""";

    private static string BatchResponse(string stepResults, string stepErrors)
        => "{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"batch\",\"result\":{\"step_results\":"
           + stepResults + ",\"step_errors\":" + stepErrors + "}}}]}";

    private sealed class StubHandler(string responseBody) : HttpMessageHandler
    {
        public List<JsonNode> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseBody, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private static HranaHttpClient Client(HttpMessageHandler handler)
        => new(new HttpClient(new NewStreamHandler(handler)) { BaseAddress = new Uri("https://db.example") });

    private static HranaBatchStatement[] Statements(int count)
        => Enumerable.Range(0, count).Select(i => new HranaBatchStatement($"INSERT INTO t VALUES ({i})")).ToArray();

    // ---- the request

    [Fact]
    public async Task N_statements_are_one_http_request_with_a_batch_of_chained_steps()
    {
        var handler = new StubHandler(BatchResponse($"[{StepOk},{StepOk},{StepOk}]", "[null,null,null]"));
        using var client = Client(handler);

        var results = await client.ExecuteChainAsync(
        [
            new HranaBatchStatement("INSERT INTO t VALUES (:v)", NamedArgs: [new NamedArg("v", HranaValue.Text("x"))]),
            new HranaBatchStatement("UPDATE t SET a = 1"),
            new HranaBatchStatement("SELECT 1", WantRows: true),
        ]);

        Assert.Equal(3, results.Count);
        var request = Assert.Single(handler.Requests);
        var requests = request["requests"]!.AsArray();
        // The batch, then the "close" every pipeline outside a transaction ends with (#14).
        Assert.Equal(2, requests.Count);
        var batch = requests[0]!;
        Assert.Equal("batch", batch["type"]!.GetValue<string>());
        Assert.Equal("close", requests[1]!["type"]!.GetValue<string>());

        var steps = batch["batch"]!["steps"]!.AsArray();
        Assert.Equal(3, steps.Count);
        Assert.Null(steps[0]!["condition"]);                      // the first step always runs
        Assert.Equal("ok", steps[1]!["condition"]!["type"]!.GetValue<string>());
        Assert.Equal(0, steps[1]!["condition"]!["step"]!.GetValue<int>());
        Assert.Equal(1, steps[2]!["condition"]!["step"]!.GetValue<int>());
        Assert.Equal("v", steps[0]!["stmt"]!["named_args"]![0]!["name"]!.GetValue<string>());
        Assert.True(steps[2]!["stmt"]!["want_rows"]!.GetValue<bool>());
    }

    [Fact]
    public async Task No_statements_means_no_request()
    {
        var handler = new StubHandler(BatchResponse("[]", "[]"));
        using var client = Client(handler);

        Assert.Empty(await client.ExecuteChainAsync([]));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Invalid_arguments_are_rejected_before_a_request()
    {
        var handler = new StubHandler(BatchResponse("[]", "[]"));
        using var client = Client(handler);

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.ExecuteChainAsync(null!));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.ExecuteChainAsync([new HranaBatchStatement(" ")]));
        Assert.Empty(handler.Requests);
    }

    // ---- the response

    [Fact]
    public async Task The_results_come_back_in_order_with_rows_and_counts()
    {
        using var client = Client(new StubHandler(BatchResponse($"[{StepOk},{StepRows}]", "[null,null]")));

        var results = await client.ExecuteChainAsync(Statements(2));

        Assert.Equal(1, results[0].AffectedRowCount);
        Assert.Equal(7L, results[1].Rows[0][0]);
        Assert.Equal(["c"], results[1].Columns);
    }

    [Fact]
    public async Task A_failed_step_throws_with_its_index_and_code_and_the_skipped_steps_are_ignored()
    {
        using var client = Client(new StubHandler(BatchResponse(
            $"[{StepOk},null,null]",
            """[null,{"message":"UNIQUE constraint failed: t.id","code":"SQLITE_CONSTRAINT"},null]""")));

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteChainAsync(Statements(3)));

        Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);
        Assert.Contains("statement 1", ex.Message, StringComparison.Ordinal);
        Assert.Contains("UNIQUE constraint failed", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_request_throws_with_the_server_code()
    {
        const string rejected = """{"baton":null,"results":[{"type":"error","error":{"message":"SQL string could not be parsed","code":"SQL_PARSE_ERROR"}}]}""";
        using var client = Client(new StubHandler(rejected));

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteChainAsync(Statements(2)));

        Assert.Equal("SQL_PARSE_ERROR", ex.HranaCode);
    }

    [Theory]
    [InlineData("""{"baton":null,"results":[]}""")]                                                          // no result entry
    [InlineData("""{"baton":null,"results":[1]}""")]                                                         // entry is not an object
    [InlineData("""{"baton":null,"results":[{"type":"ok","response":{"type":"execute","result":{}}}]}""")]   // not a batch result
    [InlineData("""{"baton":null,"results":[{"type":"ok","response":{"type":"batch","result":{}}}]}""")]     // no steps
    [InlineData("""{"baton":null,"results":[{"type":"ok","response":{"type":"batch","result":{"step_results":{},"step_errors":[]}}}]}""")] // not arrays
    public async Task A_malformed_batch_response_is_a_HranaException(string body)
    {
        using var client = Client(new StubHandler(body));

        await Assert.ThrowsAsync<HranaException>(() => client.ExecuteChainAsync(Statements(2)));
    }

    [Fact]
    public async Task A_wrong_number_of_steps_is_malformed_not_silently_shifted()
    {
        using var client = Client(new StubHandler(BatchResponse($"[{StepOk}]", "[null]")));

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteChainAsync(Statements(2)));

        Assert.StartsWith("Malformed Hrana response", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_step_with_neither_result_nor_error_is_malformed()
    {
        // Skipped steps only follow a failed one; here nothing failed, so the response cannot be trusted.
        using var client = Client(new StubHandler(BatchResponse($"[{StepOk},null]", "[null,null]")));

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteChainAsync(Statements(2)));

        Assert.StartsWith("Malformed Hrana response", ex.Message, StringComparison.Ordinal);
    }

    // ---- timeout and cancellation

    [Fact]
    public async Task The_timeout_covers_the_whole_batch()
    {
        using var client = Client(new HangingHandler());

        await Assert.ThrowsAsync<TimeoutException>(
            () => client.ExecuteChainAsync(Statements(3), TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public async Task A_cancelled_token_is_an_OperationCanceledException()
    {
        using var client = Client(new HangingHandler());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ExecuteChainAsync(Statements(3), TimeSpan.FromMinutes(5), cts.Token));

        Assert.IsNotType<TimeoutException>(ex);
    }

    /// <summary>A loopback server that accepts connections and never answers.</summary>
    private sealed class SilentServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];

        public SilentServer()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        _clients.Add(await _listener.AcceptTcpClientAsync());
                    }
                }
                catch (Exception)
                {
                    // stopped
                }
            });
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

    private static TursoBatch SlowBatch(TursoConnection connection)
    {
        var batch = new TursoBatch { Connection = connection };
        batch.BatchCommands.Add(new TursoBatchCommand("SELECT 1"));
        batch.BatchCommands.Add(new TursoBatchCommand("SELECT 2"));
        return batch;
    }

    [Fact]
    public void TursoBatch_Timeout_abandons_the_whole_batch_with_a_TimeoutException()
    {
        using var server = new SilentServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        using var batch = SlowBatch(connection);
        batch.Timeout = 1;

        Assert.Throws<TimeoutException>(() => batch.ExecuteNonQuery());
    }

    [Fact]
    public async Task TursoBatch_Cancel_stops_a_running_batch()
    {
        using var server = new SilentServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        using var batch = SlowBatch(connection);
        batch.Timeout = 0; // only Cancel() can end it

        var running = batch.ExecuteNonQueryAsync();
        await Task.Delay(300);
        batch.Cancel();

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.IsNotType<TimeoutException>(ex);
    }

    [Fact]
    public void TursoBatch_Cancel_on_an_idle_batch_does_nothing()
    {
        using var batch = new TursoBatch();

        batch.Cancel();
        batch.Cancel();
    }

    [Fact]
    public void TursoBatch_validates_before_sending_anything()
    {
        using var server = new SilentServer();
        using var connection = new TursoConnection(server.ConnectionString);
        connection.Open();
        using var batch = new TursoBatch { Connection = connection };

        batch.BatchCommands.Add(new TursoBatchCommand("SELECT 1"));
        batch.BatchCommands.Add(new TursoBatchCommand(" "));
        Assert.Throws<InvalidOperationException>(() => batch.ExecuteNonQuery()); // blank text, not a timeout

        batch.BatchCommands.Clear();
        var withUnnamed = new TursoBatchCommand("SELECT ?");
        withUnnamed.Parameters.Add(new TursoParameter { Value = 1L });
        batch.BatchCommands.Add(withUnnamed);
        Assert.Throws<InvalidOperationException>(() => batch.ExecuteNonQuery()); // unnamed parameter (#32)
    }
}
