using System.Net;
using System.Text;

namespace EfTurso.TestInfrastructure;

/// <summary>
/// Plays the part of the server for the statement a new stream that can write starts with (<c>PRAGMA foreign_keys=ON</c>), so that
/// the simulated servers behind it only see, and only answer, what each test is about. The statement itself is tested
/// in <c>TursoForeignKeysTests</c>, without this handler.
/// </summary>
internal sealed class NewStreamHandler(HttpMessageHandler server) : DelegatingHandler(server)
{
    private const string Statement =
        """{"type":"execute","stmt":{"sql":"PRAGMA foreign_keys=ON","args":[],"named_args":[],"want_rows":false}}""";

    private const string Result =
        """{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[],"affected_row_count":0,"last_insert_rowid":null}}}""";

    /// <summary>For the simulated servers that are real HTTP ones: their answer, with the result of the statement if the request has it.</summary>
    public static string Answer(string request, string answer)
        => request.Contains(Statement, StringComparison.Ordinal) ? WithResult(answer) : answer;

    /// <summary>The answer to a request that opens a stream.</summary>
    public static string WithResult(string answer)
        => answer.Replace("\"results\":[", "\"results\":[" + Result + ",", StringComparison.Ordinal);

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var added = Remove(request);
        var response = base.Send(request, cancellationToken);
        return added ? AddResult(response) : response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var added = Remove(request);
        var response = await base.SendAsync(request, cancellationToken);
        return added ? AddResult(response) : response;
    }

    private static bool Remove(HttpRequestMessage request)
    {
        if (request.Content is not { } content)
        {
            return false;
        }

        // The content of the provider is in memory, so nothing waits here.
        var body = content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!body.Contains(Statement, StringComparison.Ordinal))
        {
            return false;
        }

        var bytes = Encoding.UTF8.GetBytes(body.Replace(Statement + ",", "", StringComparison.Ordinal));
        request.Content = new ByteArrayContent(bytes) { Headers = { ContentType = content.Headers.ContentType } };
        return true;
    }

    private static HttpResponseMessage AddResult(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.OK && response.Content is { } content)
        {
            response.Content = new StreamContent(new AddingStream(content.ReadAsStream()));
            foreach (var header in content.Headers.Where(h => h.Key != "Content-Length"))
            {
                response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            if (content.Headers.ContentLength is { } length)
            {
                response.Content.Headers.ContentLength = length + Result.Length + 1;
            }
        }

        return response;
    }

    /// <summary>Adds the result after <c>"results":[</c>, and passes on everything else as it comes, delays included.</summary>
    private sealed class AddingStream(Stream inner) : Stream
    {
        private static readonly byte[] Marker = Encoding.UTF8.GetBytes("\"results\":[");

        private readonly Queue<byte> _ready = new();
        private int _matched;
        private bool _done;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_ready.Count > 0)
            {
                return Take(buffer);
            }

            var read = inner.Read(buffer);
            return Pass(buffer, read);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_ready.Count > 0)
            {
                return Take(buffer.Span);
            }

            var read = await inner.ReadAsync(buffer, cancellationToken);
            return Pass(buffer.Span, read);
        }

        private int Pass(Span<byte> buffer, int read)
        {
            if (_done || read == 0)
            {
                return read;
            }

            for (var i = 0; i < read; i++)
            {
                var value = buffer[i];
                _ready.Enqueue(value);
                if (_done)
                {
                    continue;
                }

                _matched = value == Marker[_matched] ? _matched + 1 : value == Marker[0] ? 1 : 0;
                if (_matched == Marker.Length)
                {
                    _done = true;
                    foreach (var added in Encoding.UTF8.GetBytes(Result + ","))
                    {
                        _ready.Enqueue(added);
                    }
                }
            }

            return Take(buffer);
        }

        private int Take(Span<byte> buffer)
        {
            var count = Math.Min(buffer.Length, _ready.Count);
            for (var i = 0; i < count; i++)
            {
                buffer[i] = _ready.Dequeue();
            }

            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
