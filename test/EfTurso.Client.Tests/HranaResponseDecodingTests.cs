using System.Net;
using System.Text;
using System.Text.Json;

namespace EfTurso.Client.Tests;

/// <summary>
/// The response is parsed once, from its UTF-8 bytes in a pooled buffer (#15). These tests hold what that must not
/// change: which values are accepted, how large bodies are read, and that a result does not depend on the buffer.
/// </summary>
public class HranaResponseDecodingTests
{
    // Hands out the body a few bytes at a time, as the network does.
    private sealed class SlowStream(byte[] content, int step) : MemoryStream(content)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(step, buffer.Length)]);

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(step, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => base.ReadAsync(buffer[..Math.Min(step, buffer.Length)], cancellationToken);
    }

    private sealed class StubHandler(Func<byte[]> body, int step, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StreamContent(new SlowStream(body(), step)) });
    }

    private static HranaHttpClient Client(Func<byte[]> body, int step = int.MaxValue, int? maxResponseSize = null, HttpStatusCode status = HttpStatusCode.OK)
        => new(new HttpClient(new NewStreamHandler(new StubHandler(body, step, status))) { BaseAddress = new Uri("https://db.example") }, null, maxResponseSize);

    private static byte[] Rows(string rows)
        => Encoding.UTF8.GetBytes("{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[{\"name\":\"città\"}],\"rows\":" + rows + "}}}]}");

    private static object? Decode(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return HranaHttpClient.DecodeValue(doc.RootElement);
    }

    // ---- values

    [Fact]
    public void A_blob_of_any_length_decodes_with_and_without_padding()
    {
        for (var length = 0; length <= 70; length++)
        {
            var bytes = new byte[length];
            new Random(length).NextBytes(bytes);
            var padded = Convert.ToBase64String(bytes);

            Assert.Equal(bytes, Decode($$"""{"type":"blob","base64":"{{padded}}"}"""));
            Assert.Equal(bytes, Decode($$"""{"type":"blob","base64":"{{padded.TrimEnd('=')}}"}"""));
        }
    }

    [Theory]
    [InlineData("\\/\\/\\/\\/", new byte[] { 255, 255, 255 })] // JSON allows "/" to be written as "\/"
    [InlineData("\\u0041QID", new byte[] { 1, 2, 3 })]
    [InlineData("AQID    ", new byte[] { 1, 2, 3 })]
    [InlineData("AQ=", new byte[] { 1 })]
    public void Unusual_but_valid_base64_is_accepted(string base64, byte[] expected)
        => Assert.Equal(expected, Decode($$"""{"type":"blob","base64":"{{base64}}"}"""));

    [Theory]
    [InlineData("A")]
    [InlineData("AQIDB")]
    [InlineData("AQID=")]
    [InlineData("AQID====")]
    [InlineData("A===")]
    [InlineData("AQ ID")]
    [InlineData("AQ=A")]
    [InlineData("AQID-_-_")]
    [InlineData("AQIDé")]
    public void Invalid_base64_is_a_HranaException(string base64)
        => Assert.Throws<HranaException>(() => Decode($$"""{"type":"blob","base64":"{{base64}}"}"""));

    [Theory]
    [InlineData("\"9223372036854775807\"", long.MaxValue)]
    [InlineData("\"-9223372036854775808\"", long.MinValue)]
    [InlineData("\"\\u0034\\u0032\"", 42L)]
    [InlineData("\" 42 \"", 42L)]
    [InlineData("\"+42\"", 42L)]
    [InlineData("-7", -7L)]
    public void An_integer_is_read_from_text_and_from_a_number(string value, long expected)
        => Assert.Equal(expected, Decode($$"""{"type":"integer","value":{{value}}}"""));

    [Theory]
    [InlineData("\"9223372036854775808\"")]
    [InlineData("\"4 2\"")]
    [InlineData("\"0x10\"")]
    [InlineData("\"1e3\"")]
    [InlineData("\"1,000\"")]
    public void A_text_that_is_not_an_integer_is_a_HranaException(string value)
        => Assert.Throws<HranaException>(() => Decode($$"""{"type":"integer","value":{{value}}}"""));

    [Fact]
    public void The_type_may_contain_escape_sequences()
        => Assert.Equal("x", Decode("""{"type":"\u0074ext","value":"x"}"""));

    [Fact]
    public void An_unknown_type_is_named_in_the_error()
        => Assert.Equal("Unknown Hrana value type: geometry", Assert.Throws<HranaException>(() => Decode("""{"type":"geometry"}""")).Message);

    // ---- body

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_large_body_in_small_pieces_is_read_whole(bool sync)
    {
        // Larger than the first buffer several times over, with characters of 1 to 4 bytes cut by the pieces.
        var texts = Enumerable.Range(0, 5000).Select(i => $"row {i} è € 😀").ToList();
        var body = Rows("[" + string.Join(",", texts.Select(t => "[{\"type\":\"text\",\"value\":\"" + t + "\"}]")) + "]");
        using var client = Client(() => body, step: 1021);

        var result = sync ? client.ExecuteStmt("SELECT 1") : await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal("città", Assert.Single(result.Columns));
        Assert.Equal(texts, result.Rows.Select(r => (string)r[0]!));
    }

    [Fact]
    public async Task The_size_limit_is_exact()
    {
        var body = Rows("[]");
        var size = Encoding.UTF8.GetByteCount(NewStreamHandler.WithResult(Encoding.UTF8.GetString(body)));

        using var enough = Client(() => body, step: 7, maxResponseSize: size);
        Assert.Empty((await enough.ExecuteStmtAsync("SELECT 1")).Rows);

        using var oneLess = Client(() => body, step: 7, maxResponseSize: size - 1);
        var ex = await Assert.ThrowsAsync<HranaException>(() => oneLess.ExecuteStmtAsync("SELECT 1"));
        Assert.Contains("MaxResponseSize", ex.Message);
    }

    [Fact]
    public async Task Invalid_UTF8_in_a_text_is_replaced()
    {
        var body = Rows("[[{\"type\":\"text\",\"value\":\"a#b\"}]]");
        body[Array.IndexOf(body, (byte)'#')] = 0xFF;
        using var client = Client(() => body);

        Assert.Equal("a\uFFFDb", (await client.ExecuteStmtAsync("SELECT 1")).Rows[0][0]);
    }

    [Fact]
    public async Task An_error_keeps_the_whole_body()
    {
        var text = "{\"error\":\"è rotto\",\"more\":\"" + new string('x', 40_000) + "\"}";
        using var client = Client(() => Encoding.UTF8.GetBytes(text), step: 1000, status: HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT 1"));

        Assert.Equal("Hrana HTTP 400: è rotto", ex.Message);
        Assert.Equal(text, ex.ResponseBody);
    }

    // The buffers go back to a pool that all the clients share: a result must not see the bytes of a later answer.
    [Fact]
    public async Task Results_do_not_change_when_other_requests_reuse_the_buffers()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            var kept = new List<(string Text, byte[] Blob, HranaExecuteResult Result)>();
            for (var i = 0; i < 100; i++)
            {
                var text = $"worker {worker} request {i} " + new string((char)('a' + worker), i * 40);
                var blob = Encoding.UTF8.GetBytes(text);
                using var client = Client(() => Rows($$"""[[{"type":"text","value":"{{text}}"},{"type":"blob","base64":"{{Convert.ToBase64String(blob)}}"},{"type":"integer","value":"{{i}}"}]]"""));
                kept.Add((text, blob, await client.ExecuteStmtAsync("SELECT 1")));
            }

            for (var i = 0; i < kept.Count; i++)
            {
                var row = Assert.Single(kept[i].Result.Rows);
                Assert.Equal(kept[i].Text, row[0]);
                Assert.Equal(kept[i].Blob, row[1]);
                Assert.Equal((long)i, row[2]);
            }
        })));
    }
}
