using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>An HttpClient provided by the application (#121).</summary>
public class TursoProvidedHttpClientTests
{
    private const string OneResult =
        "{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[{\"name\":\"x\",\"decltype\":null}],\"rows\":[[{\"type\":\"integer\",\"value\":\"1\"}]],\"affected_row_count\":0,\"last_insert_rowid\":null}}},{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}]}";

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<(Uri? Uri, string? Authorization)> Requests { get; } = [];

        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri, request.Headers.Authorization?.ToString()));
            return respond(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private static Task<HttpResponseMessage> Ok(HttpRequestMessage _, CancellationToken __)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(OneResult, Encoding.UTF8, "application/json") });

    private static async Task<HttpResponseMessage> Hang(HttpRequestMessage _, CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        return new HttpResponseMessage(HttpStatusCode.OK);
    }

    [Fact]
    public void Requests_use_the_provided_client_with_the_token_and_an_absolute_address()
    {
        var handler = new FakeHandler(Ok);
        using var http = new HttpClient(new NewStreamHandler(handler)); // no BaseAddress: the provider supplies the address
        using var connection = new TursoConnection("Server=https://db.example/;Token=secret", http);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";

        Assert.Equal(1L, command.ExecuteScalar());

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://db.example/v3/pipeline", request.Uri?.AbsoluteUri);
        Assert.Equal("Bearer secret", request.Authorization);
    }

    [Fact]
    public void The_provided_client_is_not_disposed_and_keeps_its_settings()
    {
        var handler = new FakeHandler(Ok);
        using var http = new HttpClient(new NewStreamHandler(handler)) { Timeout = TimeSpan.FromMinutes(7) };
        var connection = new TursoConnection("Server=https://db.example", http);
        connection.Open();
        connection.Close();
        connection.Dispose();

        Assert.False(handler.Disposed);
        Assert.Equal(TimeSpan.FromMinutes(7), http.Timeout);
        Assert.Null(http.BaseAddress);
        Assert.Same(http, connection.HttpClient);
    }

    [Fact]
    public void The_client_cannot_change_while_the_connection_is_open_and_does_not_use_the_shared_cache()
    {
        const string url = "https://provided-cache.example";
        var before = HranaHttpClient.SharedClientCountFor(url);
        using var http = new HttpClient(new NewStreamHandler(new FakeHandler(Ok)));
        using var connection = new TursoConnection("Server=" + url);
        connection.HttpClient = http;
        connection.Open();

        Assert.Throws<InvalidOperationException>(() => connection.HttpClient = null);
        Assert.Equal(before, HranaHttpClient.SharedClientCountFor(url));
    }

    [Fact]
    public void An_unsafe_server_url_is_still_rejected_with_a_provided_client()
    {
        using var http = new HttpClient(new NewStreamHandler(new FakeHandler(Ok)));
        using var connection = new TursoConnection("Server=http://db.example", http);

        Assert.Throws<ArgumentException>(connection.Open);
    }

    [Fact]
    public void The_command_timeout_still_applies_with_a_provided_client()
    {
        using var http = new HttpClient(new NewStreamHandler(new FakeHandler(Hang))); // the client has the default 100 s timeout
        using var connection = new TursoConnection("Server=https://db.example", http);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        command.CommandTimeout = 1;
        var started = DateTime.UtcNow;

        var ex = Assert.ThrowsAny<Exception>(() => command.ExecuteScalar());

        Assert.True(ex is TimeoutException || ex.InnerException is TimeoutException, ex.ToString());
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Cancellation_still_works_with_a_provided_client()
    {
        using var http = new HttpClient(new NewStreamHandler(new FakeHandler(Hang)));
        using var connection = new TursoConnection("Server=https://db.example", http);
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";
        using var cts = new CancellationTokenSource(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteScalarAsync(cts.Token));
    }

    [Fact]
    public void MaxResponseSize_still_applies_with_a_provided_client()
    {
        using var http = new HttpClient(new NewStreamHandler(new FakeHandler(Ok)));
        using var connection = new TursoConnection("Server=https://db.example;MaxResponseSize=50", http);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1";

        var ex = Assert.Throws<HranaException>(() => command.ExecuteScalar());

        Assert.Contains("MaxResponseSize", ex.Message, StringComparison.Ordinal);
    }
}
