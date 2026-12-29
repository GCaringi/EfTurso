using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>Streams are closed on the server instead of being left to expire (#14).</summary>
public class HranaStreamCloseTests
{
    private const string Exec =
        "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":0,\"last_insert_rowid\":null}}}";

    private const string Closed = "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}";

    // The answer to the get_autocommit that ends every request of a transaction (#149): the transaction is open.
    private const string InTransaction = "{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":false}}";

    private sealed class RecordingHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<JsonNode> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Requests.Add(JsonNode.Parse(body)!);
            return respond(Requests.Count);
        }
    }

    private static HttpResponseMessage Json(string json)
        => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (HranaHttpClient Client, RecordingHandler Handler) Create(Func<int, HttpResponseMessage> respond)
    {
        var handler = new RecordingHandler(respond);
        var http = new HttpClient(new NewStreamHandler(handler)) { BaseAddress = new Uri("https://db.example") };
        return (new HranaHttpClient(http), handler);
    }

    private static string?[] Types(JsonNode request)
        => request["requests"]!.AsArray().Select(r => r!["type"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task A_statement_outside_a_transaction_ends_its_pipeline_with_a_close()
    {
        var (client, handler) = Create(_ => Json("{\"baton\":null,\"results\":[" + Exec + "," + Closed + "]}"));

        var result = await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal(0, result.AffectedRowCount);
        Assert.Equal(["execute", "close"], Types(Assert.Single(handler.Requests)));
    }

    [Fact]
    public async Task Batches_and_chains_also_close_and_still_parse_their_results()
    {
        var (client, handler) = Create(n => n == 1
            ? Json("{\"baton\":null,\"results\":[" + Exec + "," + Exec + "," + Closed + "]}")
            : Json("{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"batch\",\"result\":{\"step_results\":[{\"cols\":[],\"rows\":[],\"affected_row_count\":0,\"last_insert_rowid\":null}],\"step_errors\":[null]}}}," + Closed + "]}"));

        var outcomes = await client.ExecuteBatchAsync([new HranaBatchStatement("SELECT 1", null, null, false), new HranaBatchStatement("SELECT 2", null, null, false)]);
        var chain = await client.ExecuteChainAsync([new HranaBatchStatement("SELECT 1", null, null, false)]);

        Assert.Equal(2, outcomes.Count);
        Assert.Single(chain);
        Assert.Equal(["execute", "execute", "close"], Types(handler.Requests[0]));
        Assert.Equal(["batch", "close"], Types(handler.Requests[1]));
    }

    [Fact]
    public async Task Inside_a_transaction_the_stream_stays_open_and_the_baton_is_reused()
    {
        // The first request of a transaction carries its BEGIN, so it has two results.
        var (client, handler) = Create(n => Json("{\"baton\":\"b" + n + "\",\"results\":[" + (n == 1 ? Exec + "," : "") + Exec + "," + InTransaction + "]}"));

        client.BeginTransactionStream();
        await client.ExecuteStmtAsync("INSERT INTO t VALUES (1)");
        await client.ExecuteStmtAsync("INSERT INTO t VALUES (2)");

        Assert.All(handler.Requests, r => Assert.DoesNotContain("close", Types(r)));
        Assert.Null(handler.Requests[0]["baton"]);
        Assert.Equal("b1", handler.Requests[1]["baton"]!.GetValue<string>());
    }

    [Fact]
    public async Task After_the_transaction_the_next_request_closes_the_stream_again()
    {
        var (client, handler) = Create(n => n switch
        {
            1 => Json("{\"baton\":\"b1\",\"results\":[" + Exec + "," + Exec + "," + InTransaction + "]}"),
            2 => Json("{\"baton\":\"b2\",\"results\":[" + Exec + "]}"),
            _ => Json("{\"baton\":null,\"results\":[" + Exec + "," + Closed + "]}"),
        });

        client.BeginTransactionStream();
        await client.ExecuteStmtAsync("INSERT INTO t VALUES (1)");
        await client.ExecuteStmtAsync("COMMIT");
        client.EndTransactionStream();
        await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal(["execute", "close"], Types(handler.Requests[2]));
    }

    [Fact]
    public async Task Disposing_with_an_open_stream_sends_a_close_with_its_baton()
    {
        var (client, handler) = Create(_ => Json("{\"baton\":\"open\",\"results\":[" + Exec + "," + Exec + "," + InTransaction + "]}"));
        client.BeginTransactionStream();
        await client.ExecuteStmtAsync("INSERT INTO t VALUES (1)"); // carries the BEGIN

        client.Dispose();

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("open", handler.Requests[1]["baton"]!.GetValue<string>());
        Assert.Equal(["close"], Types(handler.Requests[1]));
    }

    [Fact]
    public async Task Disposing_without_an_open_stream_sends_nothing()
    {
        var (client, handler) = Create(_ => Json("{\"baton\":null,\"results\":[" + Exec + "," + Closed + "]}"));
        await client.ExecuteStmtAsync("SELECT 1");

        client.Dispose();

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_failing_close_on_dispose_is_swallowed()
    {
        var (client, handler) = Create(n => n == 1
            ? Json("{\"baton\":\"open\",\"results\":[" + Exec + "," + Exec + "," + InTransaction + "]}")
            : throw new HttpRequestException("network down"));
        client.BeginTransactionStream();
        await client.ExecuteStmtAsync("INSERT INTO t VALUES (1)"); // carries the BEGIN

        client.Dispose();

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Dispose_does_not_hang_when_the_server_does_not_answer()
    {
        var gate = new TaskCompletionSource();
        var handler = new HangingAfterFirstHandler(gate.Task);
        var http = new HttpClient(new NewStreamHandler(handler)) { BaseAddress = new Uri("https://db.example") };
        var client = new HranaHttpClient(http);
        client.BeginTransactionStream();
        await client.ExecuteStmtAsync("INSERT INTO t VALUES (1)"); // carries the BEGIN

        var started = DateTime.UtcNow;
        client.Dispose();
        var elapsed = DateTime.UtcNow - started;
        gate.SetResult();

        Assert.True(elapsed < HranaHttpClient.CloseTimeout + TimeSpan.FromSeconds(3), $"Dispose took {elapsed}");
    }

    private sealed class HangingAfterFirstHandler(Task gate) : HttpMessageHandler
    {
        private int _calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                return Json("{\"baton\":\"open\",\"results\":[" + Exec + "," + Exec + "," + InTransaction + "]}");
            }

            await Task.WhenAny(gate, Task.Delay(Timeout.Infinite, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            return Json("{}");
        }
    }
}
