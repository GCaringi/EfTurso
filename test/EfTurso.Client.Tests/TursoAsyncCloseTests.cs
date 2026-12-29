using System.Data;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>Closing a connection asynchronously awaits the <c>close</c> of an open stream instead of blocking the thread (#146).</summary>
public class TursoAsyncCloseTests
{
    private const string Exec =
        "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":0,\"last_insert_rowid\":null}}}";

    private const string InTransaction = "{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":false}}";

    // Answers the first request of a transaction with an open stream, then leaves the close to the test.
    private sealed class Server(Func<CancellationToken, Task<HttpResponseMessage>> onClose) : HttpMessageHandler
    {
        public List<JsonNode> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
            return Requests.Count == 1
                ? Json("{\"baton\":\"open\",\"results\":[" + Exec + "," + Exec + "," + InTransaction + "]}")
                : await onClose(cancellationToken);
        }
    }

    private static HttpResponseMessage Json(string json)
        => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    // An open connection whose stream is still open: a statement ran in a transaction nobody ended.
    private static TursoConnection OpenWithStream(Server server)
    {
        var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(server)));
        connection.Open();
        using var command = connection.CreateCommand();
        command.Transaction = connection.BeginTransaction();
        command.CommandText = "INSERT INTO t VALUES (1)";
        command.ExecuteNonQuery();
        return connection;
    }

    private static Task CloseAsync(TursoConnection connection, bool dispose)
        => dispose ? connection.DisposeAsync().AsTask() : connection.CloseAsync();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_caller_gets_its_thread_back_while_the_server_has_not_answered(bool dispose)
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new Server(token => answer.Task.WaitAsync(token));
        var connection = OpenWithStream(server);
        var changes = new List<(ConnectionState Original, ConnectionState Current)>();
        connection.StateChange += (_, e) => changes.Add((e.OriginalState, e.CurrentState));

        var closing = CloseAsync(connection, dispose);

        Assert.False(closing.IsCompleted); // the synchronous close returns only after the answer or the timeout
        Assert.Equal(ConnectionState.Closed, connection.State);

        answer.SetResult(Json("{}"));
        await closing;

        Assert.Equal(2, server.Requests.Count);
        Assert.Equal("open", server.Requests[1]["baton"]!.GetValue<string>());
        Assert.Equal("close", Assert.Single(server.Requests[1]["requests"]!.AsArray())!["type"]!.GetValue<string>());
        Assert.Equal([(ConnectionState.Open, ConnectionState.Closed)], changes);
        Assert.Null(connection.CurrentTransaction);
    }

    [Fact]
    public async Task It_gives_up_after_the_timeout_when_the_server_never_answers()
    {
        var cancelled = false;
        var connection = OpenWithStream(new Server(async token =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                throw;
            }

            return Json("{}");
        }));

        await connection.CloseAsync().WaitAsync(HranaHttpClient.CloseTimeout + TimeSpan.FromSeconds(10));

        Assert.True(cancelled);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public async Task A_failing_close_is_swallowed()
    {
        var server = new Server(_ => throw new HttpRequestException("network down"));
        var connection = OpenWithStream(server);

        await connection.DisposeAsync();

        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task Closing_again_sends_nothing_more_and_the_connection_can_be_reopened()
    {
        var server = new Server(_ => Task.FromResult(Json("{}")));
        var connection = OpenWithStream(server);

        await connection.CloseAsync();
        await connection.CloseAsync();
        connection.Close();
        Assert.Equal(2, server.Requests.Count);

        connection.Open();
        Assert.Equal(ConnectionState.Open, connection.State);

        await connection.DisposeAsync();
        await connection.DisposeAsync();
        Assert.Equal(ConnectionState.Closed, connection.State);
        Assert.Equal(2, server.Requests.Count); // the new client never opened a stream
    }

    // The old close is still waiting for the server when the connection is opened again: it must not touch the new client.
    [Fact]
    public async Task A_connection_reopened_during_the_close_stays_open()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = OpenWithStream(new Server(token => answer.Task.WaitAsync(token)));

        var closing = connection.CloseAsync();
        connection.Open();
        answer.SetResult(Json("{}"));
        await closing;

        Assert.Equal(ConnectionState.Open, connection.State);
        Assert.NotNull(connection.GetOpenClient());
        connection.Close();
    }
}
