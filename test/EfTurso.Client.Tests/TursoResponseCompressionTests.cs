using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>The client the provider owns asks for compressed responses and reads them (#150).</summary>
public sealed class TursoResponseCompressionTests : IDisposable
{
    private const int TextLength = 20_000;

    // One row with a long text: much smaller compressed than not.
    private static readonly byte[] _plain = Encoding.UTF8.GetBytes(NewStreamHandler.WithResult(
        "{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[{\"name\":\"x\",\"decltype\":null}],\"rows\":[[{\"type\":\"text\",\"value\":\""
        + new string('a', TextLength)
        + "\"}]],\"affected_row_count\":0,\"last_insert_rowid\":null}}},{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}]}"));

    private readonly HttpListener _listener = new();
    private readonly string _url;
    private readonly ConcurrentQueue<string?> _acceptEncodings = new();

    // The encoding of the answers; null sends them as they are.
    private volatile string? _encoding;

    // When set, the answer says it is compressed but its body is this one.
    private volatile byte[]? _corrupt;

    private volatile int _status = 200;

    public TursoResponseCompressionTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        _listener.Prefixes.Add(_url + "/");
        _listener.Start();
        new Thread(Serve) { IsBackground = true }.Start();
    }

    public void Dispose() => _listener.Close();

    private void Serve()
    {
        while (true)
        {
            try
            {
                var context = _listener.GetContext();
                _acceptEncodings.Enqueue(context.Request.Headers["Accept-Encoding"]);
                context.Request.InputStream.CopyTo(Stream.Null);

                var body = _plain;
                if (_encoding is { } encoding)
                {
                    body = _corrupt ?? Compress(encoding);
                    context.Response.AddHeader("Content-Encoding", encoding);
                }

                context.Response.StatusCode = _status;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = body.Length;
                context.Response.OutputStream.Write(body);
                context.Response.Close();
            }
            catch (Exception) when (!_listener.IsListening)
            {
                return; // the test is over
            }
            catch (Exception)
            {
                // The client gave up on this answer (over the size limit): serve the next request.
            }
        }
    }

    private static byte[] Compress(string encoding)
    {
        using var result = new MemoryStream();
        using (Stream compressor = encoding switch
        {
            "gzip" => new GZipStream(result, CompressionLevel.Optimal, leaveOpen: true),
            "deflate" => new ZLibStream(result, CompressionLevel.Optimal, leaveOpen: true),
            "br" => new BrotliStream(result, CompressionLevel.Optimal, leaveOpen: true),
#if NET11_0_OR_GREATER
            "zstd" => new ZstandardStream(result, CompressionLevel.Optimal, leaveOpen: true),
#endif
            _ => throw new ArgumentOutOfRangeException(nameof(encoding), encoding, null),
        })
        {
            compressor.Write(_plain);
        }

        return result.ToArray();
    }

    private async Task<string> ReadTextAsync(bool async, string extra = "", HttpClient? provided = null)
    {
        var connectionString = $"Server={_url};Token=secret{extra}";
        await using var connection = provided is null
            ? new TursoConnection(connectionString)
            : new TursoConnection(connectionString, provided);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT x";
        return (string)(async ? await command.ExecuteScalarAsync() : command.ExecuteScalar())!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_request_asks_for_a_compressed_response(bool async)
    {
        Assert.Equal(TextLength, (await ReadTextAsync(async)).Length); // a server that does not compress still works

        var accepted = Assert.Single(_acceptEncodings)?.Split(',', StringSplitOptions.TrimEntries) ?? [];
        Assert.Contains("gzip", accepted); // the only encoding Turso Cloud answers with
        Assert.Contains("br", accepted);
        Assert.Contains("deflate", accepted);
#if NET11_0_OR_GREATER
        Assert.Contains("zstd", accepted);
#else
        Assert.DoesNotContain("zstd", accepted); // .NET 10 cannot read it
#endif
    }

    [Theory]
    [InlineData("gzip", true)]
    [InlineData("gzip", false)]
    [InlineData("deflate", true)]
    [InlineData("deflate", false)]
    [InlineData("br", true)]
    [InlineData("br", false)]
#if NET11_0_OR_GREATER
    [InlineData("zstd", true)]
    [InlineData("zstd", false)]
#endif
    public async Task A_compressed_response_is_read(string encoding, bool async)
    {
        _encoding = encoding;

        Assert.Equal(new string('a', TextLength), await ReadTextAsync(async));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MaxResponseSize_limits_the_decompressed_size(bool async)
    {
        _encoding = "gzip";
        Assert.True(Compress("gzip").Length < 1_000); // far below both limits: only the decompressed size can exceed them

        var ex = await Assert.ThrowsAsync<HranaException>(() => ReadTextAsync(async, $";MaxResponseSize={_plain.Length - 1}"));
        Assert.Contains("MaxResponseSize", ex.Message, StringComparison.Ordinal);

        Assert.Equal(TextLength, (await ReadTextAsync(async, $";MaxResponseSize={_plain.Length}")).Length);
    }

    [Theory]
    [InlineData("gzip", true)]
    [InlineData("gzip", false)]
    [InlineData("deflate", true)]
    [InlineData("deflate", false)]
    [InlineData("br", true)]
    [InlineData("br", false)]
#if NET11_0_OR_GREATER
    [InlineData("zstd", true)]
    [InlineData("zstd", false)]
#endif
    public async Task A_response_that_cannot_be_decompressed_is_a_HranaException(string encoding, bool async)
    {
        _encoding = encoding;
        _corrupt = Encoding.UTF8.GetBytes("<html>this is not compressed, whatever the header says</html>");

        var ex = await Assert.ThrowsAsync<HranaException>(() => ReadTextAsync(async));

        Assert.StartsWith("Malformed Hrana response", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.InnerException);
        Assert.False(ex.IsTransient);

        // A truncated body.
        _corrupt = Compress(encoding)[..20];
        await Assert.ThrowsAsync<HranaException>(() => ReadTextAsync(async));

        // The next command of a new connection is not affected.
        _corrupt = null;
        Assert.Equal(TextLength, (await ReadTextAsync(async)).Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_error_status_is_kept_when_its_body_cannot_be_decompressed(bool async)
    {
        _encoding = "gzip";
        _corrupt = Encoding.UTF8.GetBytes("Service Unavailable");
        _status = 503;

        var ex = await Assert.ThrowsAsync<HranaException>(() => ReadTextAsync(async));

        Assert.Equal(503, ex.StatusCode);
        Assert.True(ex.IsTransient); // still retried
    }

    [Fact]
    public async Task A_provided_client_decides_by_itself()
    {
        using var plain = new HttpClient(new SocketsHttpHandler());
        Assert.Equal(TextLength, (await ReadTextAsync(async: true, provided: plain)).Length);
        Assert.Null(Assert.Single(_acceptEncodings));

        _encoding = "gzip";
        using var compressed = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip });
        Assert.Equal(TextLength, (await ReadTextAsync(async: true, provided: compressed)).Length);
        Assert.Equal("gzip", _acceptEncodings.Last());
    }
}
