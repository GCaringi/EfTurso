namespace EfTurso.Client.Tests;

/// <summary>
/// The bearer token travels in the Authorization header, so the transport must be validated when the
/// client is created, before any request is sent.
/// </summary>
public class HranaHttpClientUrlTests
{
    [Theory]
    [InlineData("https://db-org.turso.io")]
    [InlineData("libsql://db-org.turso.io")]
    [InlineData("turso://db-org.turso.io")]
    [InlineData("http://localhost:8080")]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://[::1]:8080")]
    public void Constructor_AcceptsSecureOrLoopbackUrls(string url)
    {
        using var client = new HranaHttpClient(url, "token");
    }

    [Theory]
    [InlineData("http://db-org.turso.io")]
    [InlineData("ftp://db-org.turso.io")]
    [InlineData("file:///tmp/db")]
    [InlineData("not a url")]
    [InlineData("https://user:pass@db-org.turso.io")]
    public void Constructor_RejectsInsecureOrMalformedUrls(string url)
    {
        Assert.Throws<ArgumentException>(() => new HranaHttpClient(url, "token"));
    }
}
