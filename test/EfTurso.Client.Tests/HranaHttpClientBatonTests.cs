using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>
/// The baton identifies the server-side stream, so a failed request must never leave a stale one behind.
/// </summary>
public class HranaHttpClientBatonTests
{
    private const string Result = """{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[],"affected_row_count":0,"last_insert_rowid":null}}}""";
    private const string OkWithBaton = "{\"baton\":\"b1\",\"results\":[" + Result + "]}";
    private const string OkNoBaton = "{\"baton\":null,\"results\":[" + Result + "]}";
    private const string OkMissingBaton = "{\"results\":[" + Result + "]}";

    private sealed class StubHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string?> BatonsSent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            BatonsSent.Add(JsonNode.Parse(body)!["baton"]?.GetValue<string>());
            return respond(BatonsSent.Count);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HranaHttpClient Create(StubHandler handler)
        => new(new HttpClient(new NewStreamHandler(handler)) { BaseAddress = new Uri("https://db.example") });

    [Fact]
    public async Task FailureOutsideATransaction_DoesNotReuseTheBaton()
    {
        var handler = new StubHandler(call => call == 2
            ? throw new HttpRequestException("network down")
            : Json(OkNoBaton));
        using var client = Create(handler);

        await client.ExecuteStmtAsync("SELECT 1");
        await Assert.ThrowsAsync<HttpRequestException>(() => client.ExecuteStmtAsync("SELECT 1"));
        await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal<string?>([null, null, null], handler.BatonsSent);
    }

    [Fact]
    public async Task FailureInsideATransaction_BreaksTheClientUntilRollback()
    {
        var handler = new StubHandler(call => call switch
        {
            1 => Json(OkWithBaton),
            2 => Json("{\"error\":\"stream not found\"}", HttpStatusCode.BadRequest),
            _ => Json(OkNoBaton),
        });
        using var client = Create(handler);

        await client.ExecuteStmtAsync("BEGIN");
        await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("INSERT INTO t VALUES (1)"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ExecuteStmtAsync("INSERT INTO t VALUES (2)"));

        // ROLLBACK is absorbed locally (the server already discarded the stream) and heals the client.
        await client.ExecuteStmtAsync("ROLLBACK");
        await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal<string?>([null, "b1", null], handler.BatonsSent);
    }

    [Fact]
    public async Task ResponseWithoutBaton_ClearsThePreviousOne()
    {
        var handler = new StubHandler(call => call switch
        {
            1 => Json(OkWithBaton),
            2 => Json(OkMissingBaton),
            _ => Json(OkNoBaton),
        });
        using var client = Create(handler);

        await client.ExecuteStmtAsync("BEGIN");
        await client.ExecuteStmtAsync("SELECT 1");
        await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal<string?>([null, "b1", null], handler.BatonsSent);
    }

    /// <summary>Holds the first request until the test releases it, then answers with a baton.</summary>
    private sealed class HeldHandler : HttpMessageHandler
    {
        public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string?> BatonsSent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            BatonsSent.Add(JsonNode.Parse(body)!["baton"]?.GetValue<string>());
            if (BatonsSent.Count > 1)
            {
                return Json(OkNoBaton);
            }

            Received.SetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return Json(OkWithBaton);
        }
    }

    [Fact]
    public async Task ResetStream_WaitsForTheRequestInFlight_AndDropsItsBaton()
    {
        var handler = new HeldHandler();
        using var client = new HranaHttpClient(new HttpClient(new NewStreamHandler(handler)) { BaseAddress = new Uri("https://db.example") });

        var request = client.ExecuteStmtAsync("SELECT 1");
        await handler.Received.Task;
        var reset = Task.Run(client.ResetStream);

        // Without the lock the reset ends here, and the answer that arrives later brings its baton back.
        await Task.WhenAny(reset, Task.Delay(200));
        Assert.False(reset.IsCompleted);

        handler.Release.SetResult();
        await request;
        await reset;
        await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal<string?>([null, null], handler.BatonsSent);
    }
}
