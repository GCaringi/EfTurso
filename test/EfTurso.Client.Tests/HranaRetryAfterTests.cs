using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>The <c>Retry-After</c> header of a failed response is kept on <see cref="HranaException.RetryAfter"/> (#40).</summary>
public class HranaRetryAfterTests
{
    private sealed class StubHandler(HttpStatusCode status, Action<HttpResponseMessage> configure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent("busy", Encoding.UTF8, "text/plain") };
            configure(response);
            return Task.FromResult(response);
        }
    }

    private static async Task<HranaException> Fail(HttpStatusCode status, Action<HttpResponseMessage> configure)
    {
        using var client = new HranaHttpClient(new HttpClient(new NewStreamHandler(new StubHandler(status, configure))) { BaseAddress = new Uri("https://db.example") });
        return await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT 1"));
    }

    [Fact]
    public async Task Seconds_are_captured()
    {
        var ex = await Fail((HttpStatusCode)429, r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7)));

        Assert.Equal(429, ex.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(7), ex.RetryAfter);
        Assert.True(ex.IsTransient);
    }

    [Fact]
    public async Task A_date_is_converted_to_a_delay()
    {
        var ex = await Fail(HttpStatusCode.ServiceUnavailable, r => r.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(30)));

        Assert.NotNull(ex.RetryAfter);
        Assert.InRange(ex.RetryAfter!.Value, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(31));
    }

    [Fact]
    public async Task Without_the_header_there_is_no_delay()
    {
        var ex = await Fail((HttpStatusCode)429, _ => { });

        Assert.Null(ex.RetryAfter);
    }

    [Fact]
    public void A_zero_or_past_value_means_no_delay()
    {
        Assert.Null(HranaHttpClient.ReadRetryAfter(null));
        Assert.Null(HranaHttpClient.ReadRetryAfter(new RetryConditionHeaderValue(TimeSpan.Zero)));
        Assert.Null(HranaHttpClient.ReadRetryAfter(new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMinutes(-5))));
        Assert.Null(new HranaException("x", 503, null, TimeSpan.FromSeconds(-1)).RetryAfter);
    }
}
