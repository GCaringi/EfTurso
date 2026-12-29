using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>
/// HTTP error messages end up in logs: they must be short and on one line, while the full body
/// stays available on <see cref="HranaException.ResponseBody"/>.
/// </summary>
public class HranaHttpClientErrorMessageTests
{
    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/html") });
    }

    private static async Task<HranaException> Fail(HttpStatusCode status, string body)
    {
        using var client = new HranaHttpClient(new HttpClient(new NewStreamHandler(new StubHandler(status, body))) { BaseAddress = new Uri("https://db.example") });
        return await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT 1"));
    }

    [Fact]
    public async Task LargeHtmlBody_IsTruncatedInTheMessage_AndKeptInResponseBody()
    {
        var body = "<html>\r\n<body>" + new string('x', 5000) + "</body>\n</html>";

        var ex = await Fail(HttpStatusCode.BadGateway, body);

        Assert.Equal(502, ex.StatusCode);
        Assert.True(ex.Message.Length < 600, $"Message is {ex.Message.Length} characters long");
        Assert.DoesNotContain('\n', ex.Message);
        Assert.DoesNotContain('\r', ex.Message);
        Assert.EndsWith("...", ex.Message);
        Assert.Equal(body, ex.ResponseBody);
    }

    [Fact]
    public async Task JsonErrorBody_UsesTheErrorField()
    {
        var ex = await Fail(HttpStatusCode.BadRequest, "{\"error\":\"stream not found\"}");

        Assert.Equal("Hrana HTTP 400: stream not found", ex.Message);
    }

    [Fact]
    public async Task LongJsonError_IsTruncatedToo()
    {
        var ex = await Fail(HttpStatusCode.BadRequest, "{\"error\":\"" + new string('e', 2000) + "\"}");

        Assert.True(ex.Message.Length < 600);
        Assert.EndsWith("...", ex.Message);
    }

    [Theory]
    [InlineData("a\r\n\r\n  b\tc", "a b c")]
    [InlineData("  padded  ", "padded")]
    [InlineData("", "")]
    public void ExtractHttpError_CollapsesWhitespaceAndLineBreaks(string body, string expected)
        => Assert.Equal(expected, HranaHttpClient.ExtractHttpError(body));

    [Fact]
    public void ExtractHttpError_ShortBody_IsNotTruncated()
    {
        var body = new string('y', HranaHttpClient.MaxHttpErrorLength);

        Assert.Equal(body, HranaHttpClient.ExtractHttpError(body));
    }
}
