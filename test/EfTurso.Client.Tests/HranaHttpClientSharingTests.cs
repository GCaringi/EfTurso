using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>The shared HttpClient cache, the per-request token and the response size limit (#27).</summary>
public class HranaHttpClientSharingTests
{
    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string?> Authorizations { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorizations.Add(request.Headers.Authorization?.ToString());
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(string json)
        => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private const string OneResult =
        "{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":0,\"last_insert_rowid\":null}}}]}";

    [Fact]
    public void Different_tokens_for_the_same_server_share_one_HttpClient()
    {
        const string url = "https://shared-tokens.example";
        var before = HranaHttpClient.SharedClientCountFor(url);

        for (var i = 0; i < 20; i++)
        {
            using var client = new HranaHttpClient(url, "token-" + i);
        }

        Assert.Equal(before + 1, HranaHttpClient.SharedClientCountFor(url));
    }

    [Fact]
    public void A_different_connection_lifetime_gets_its_own_client()
    {
        const string url = "https://lifetime.example";
        var before = HranaHttpClient.SharedClientCountFor(url);

        using var a = new HranaHttpClient(url, "t", connectionLifetime: TimeSpan.FromSeconds(30));
        using var b = new HranaHttpClient(url, "t", connectionLifetime: TimeSpan.FromSeconds(30));
        using var c = new HranaHttpClient(url, "t", connectionLifetime: TimeSpan.Zero);

        Assert.Equal(before + 2, HranaHttpClient.SharedClientCountFor(url));
    }

    [Fact]
    public void A_negative_lifetime_or_a_zero_size_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HranaHttpClient("https://x.example", "t", connectionLifetime: TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HranaHttpClient("https://x.example", "t", maxResponseSize: 0));
    }

    [Fact]
    public async Task The_token_is_sent_with_each_request_not_stored_on_the_shared_client()
    {
        var handler = new CapturingHandler(_ => Ok(OneResult));
        var http = new HttpClient(new NewStreamHandler(handler)) { BaseAddress = new Uri("https://db.example") };

        using var withToken = new HranaHttpClient(http, token: "secret-1");
        using var other = new HranaHttpClient(http, token: "secret-2");
        using var anonymous = new HranaHttpClient(http);
        await withToken.ExecuteStmtAsync("SELECT 1");
        await other.ExecuteStmtAsync("SELECT 1");
        await anonymous.ExecuteStmtAsync("SELECT 1");

        Assert.Equal(["Bearer secret-1", "Bearer secret-2", null], handler.Authorizations);
        Assert.Null(http.DefaultRequestHeaders.Authorization);
    }

    [Fact]
    public async Task A_response_over_the_limit_is_refused_while_reading()
    {
        var huge = "{\"baton\":null,\"results\":[],\"pad\":\"" + new string('x', 5000) + "\"}";
        var http = new HttpClient(new NewStreamHandler(new CapturingHandler(_ => Ok(huge)))) { BaseAddress = new Uri("https://db.example") };
        using var client = new HranaHttpClient(http, maxResponseSize: 1000);

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT 1"));

        Assert.Contains("1000 bytes", ex.Message, StringComparison.Ordinal);
        Assert.Contains("MaxResponseSize", ex.Message, StringComparison.Ordinal);
        Assert.False(ex.IsTransient);
    }

    [Fact]
    public async Task A_declared_length_over_the_limit_is_refused_before_reading()
    {
        var http = new HttpClient(new NewStreamHandler(new CapturingHandler(_ =>
        {
            var response = Ok(OneResult);
            response.Content.Headers.ContentLength = 10_000_000;
            return response;
        }))) { BaseAddress = new Uri("https://db.example") };
        using var client = new HranaHttpClient(http, maxResponseSize: 1_000_000);

        await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT 1"));
    }

    [Fact]
    public async Task An_oversized_error_body_is_limited_too()
    {
        var http = new HttpClient(new NewStreamHandler(new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent(new string('x', 5000)),
        }))) { BaseAddress = new Uri("https://db.example") };
        using var client = new HranaHttpClient(http, maxResponseSize: 1000);

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT 1"));

        Assert.Contains("larger than the limit", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_normal_response_passes_with_a_small_limit()
    {
        var http = new HttpClient(new NewStreamHandler(new CapturingHandler(_ => Ok(OneResult)))) { BaseAddress = new Uri("https://db.example") };
        using var client = new HranaHttpClient(http, maxResponseSize: NewStreamHandler.WithResult(OneResult).Length);

        var result = await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal(0, result.AffectedRowCount);
    }

    [Fact]
    public void The_connection_string_sets_the_limit_and_the_lifetime()
    {
        var builder = new TursoConnectionStringBuilder("Server=https://db.example;Token=t;MaxResponseSize=1048576;ConnectionLifetime=30");

        Assert.Equal(1_048_576, builder.MaxResponseSize);
        Assert.Equal(30, builder.ConnectionLifetime);
        Assert.Null(new TursoConnectionStringBuilder("Server=https://db.example").MaxResponseSize);

        builder.ConnectionLifetime = 0;
        builder.MaxResponseSize = null;
        Assert.Contains("ConnectionLifetime=0", builder.ConnectionString, StringComparison.Ordinal);
        Assert.DoesNotContain("MaxResponseSize", builder.ConnectionString, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MaxResponseSize=0")]
    [InlineData("MaxResponseSize=-5")]
    [InlineData("MaxResponseSize=big")]
    [InlineData("ConnectionLifetime=-1")]
    [InlineData("ConnectionLifetime=1.5")]
    public void Bad_values_are_rejected_when_the_connection_opens(string option)
    {
        using var connection = new TursoConnection("Server=http://127.0.0.1:1;" + option);

        Assert.Throws<ArgumentException>(connection.Open);
    }
}
