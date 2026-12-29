using System.Diagnostics;
using System.Text.Json;

namespace EfTurso.Client;

/// <summary>
/// The answer to a <c>/v3/cursor</c> request for one query (#145): the rows are read from the network while the
/// application asks for them, instead of all at the start. The answer has one JSON object per line: the baton, the
/// columns (<c>step_begin</c>), each row, and <c>step_end</c>. The query is the second step: the first one turns the
/// foreign keys on, and its lines are skipped.
/// </summary>
/// <remarks>
/// The cursor has a stream of its own on the server and does not touch the state of the client, so other commands can
/// run on the connection while it is open. An answer that stops before <c>step_end</c> is always an error: Turso Cloud
/// cuts it when the application stops reading for too long, and the rows read so far must not pass for the whole result.
/// </remarks>
internal sealed class HranaCursor : IDisposable
{
    private enum Entry
    {
        Other,
        Begin,
        Row,
        End,
    }

    private const int QueryStep = 1;

    private readonly HranaHttpClient _client;
    private readonly HttpResponseMessage _response;
    private readonly TimeSpan _timeout;
    private readonly CancellationTokenSource _execution;
    private readonly PooledBuffer _buffer = new();
    private Stream? _stream;
    private int _start; // where the first line not used yet begins in the buffer
    private int _searched; // up to where that line has been searched for its end
    private string? _baton;
    private Uri? _streamUri;
    private bool _first = true;
    private bool _queryStarted;
    private bool _reading;
    private bool _bufferLost;
    private bool _completed;
    private Exception? _failure;
    private int _disposed;
    private Activity? _activity;

    /// <param name="client">The client that sent the request.</param>
    /// <param name="response">The answer, with a success status and the body not read yet. The cursor disposes it.</param>
    /// <param name="timeout">How long each wait for the server may take. The time the application spends between two rows does not count.</param>
    /// <param name="execution">What <see cref="TursoCommand.Cancel"/> cancels.</param>
    public HranaCursor(HranaHttpClient client, HttpResponseMessage response, TimeSpan timeout, CancellationTokenSource execution)
    {
        _client = client;
        _response = response;
        _timeout = timeout;
        _execution = execution;
    }

    public IReadOnlyList<string> Columns { get; private set; } = [];

    public IReadOnlyList<string?> DeclaredTypes { get; private set; } = [];

    /// <summary>The row of the last <see cref="ReadAsync"/> that returned true.</summary>
    public IReadOnlyList<object?> Row { get; private set; } = [];

    /// <summary>Takes over the span of the request, which has started well: it ends with the cursor.</summary>
    public void Trace(Activity activity)
    {
        _activity = activity;
        if (Volatile.Read(ref _disposed) != 0)
        {
            EndTrace(); // the connection was closed in the meantime
        }
    }

    private void EndTrace() => TursoTracing.StopDetached(Interlocked.Exchange(ref _activity, null));

    /// <summary>Reads up to the columns. Throws the error of the server when the query did not start.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (await NextAsync(cancellationToken).ConfigureAwait(false) != Entry.Begin)
        {
            throw Fail(HranaHttpClient.Malformed("the cursor does not begin with the columns."));
        }
    }

    /// <summary>Moves to the next row; false after the last one.</summary>
    public async ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (_completed)
        {
            return false;
        }

        switch (await NextAsync(cancellationToken).ConfigureAwait(false))
        {
            case Entry.Row:
                return true;
            case Entry.End:
                _completed = true;
                Dispose();
                return false;
            default:
                throw Fail(HranaHttpClient.Malformed("the cursor has the columns twice."));
        }
    }

    /// <summary>
    /// The synchronous <see cref="ReadAsync"/>. Most rows are in the buffer already. When the thread has to wait for the
    /// network it waits for the asynchronous read, because a synchronous one can be neither timed out nor cancelled.
    /// </summary>
    public bool Read()
    {
        var read = ReadAsync(CancellationToken.None);
        return read.IsCompleted ? read.GetAwaiter().GetResult() : read.AsTask().GetAwaiter().GetResult();
    }

    private async ValueTask<Entry> NextAsync(CancellationToken cancellationToken)
    {
        if (_failure is not null)
        {
            // Never "no more rows": the result is not complete.
            throw new InvalidOperationException("The reader cannot go on after an error: the result is not complete.", _failure);
        }

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        try
        {
            while (true)
            {
                while (TryTakeLine(out var line))
                {
                    if (Accept(line) is var entry and not Entry.Other)
                    {
                        return entry;
                    }
                }

                await FillAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Fail(ex);
            throw;
        }
    }

    private bool TryTakeLine(out ReadOnlyMemory<byte> line)
    {
        var written = _buffer.Written;
        var end = written.Span[_searched..].IndexOf((byte)'\n');
        var length = (end < 0 ? written.Length : _searched + end) - _start;
        if (length > _client.MaxResponseSize)
        {
            throw _client.ResponseTooLarge();
        }

        if (end < 0)
        {
            _searched = written.Length;
            line = default;
            return false;
        }

        line = written.Slice(_start, length);
        _start = _searched = _searched + end + 1;
        return true;
    }

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        _buffer.RemoveHead(_start);
        _searched -= _start;
        _start = 0;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_execution.Token, cancellationToken);
        if (_timeout != Timeout.InfiniteTimeSpan)
        {
            linked.CancelAfter(_timeout);
        }

        int read;
        _reading = true;
        try
        {
            _stream ??= await _response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            read = await _stream.ReadAsync(_buffer.GetMemory(), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!_execution.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw HranaHttpClient.TimedOut(_timeout, ex);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException || HranaHttpClient.IsCorruptCompression(ex))
        {
            throw Interrupted(ex);
        }

        _reading = false;
        if (read == 0)
        {
            throw Interrupted(null);
        }

        _buffer.Advance(read);
    }

    private static HranaException Interrupted(Exception? inner)
    {
        const string Message =
            "The server stopped sending the result before its end, so the rows read are not all of them. Turso Cloud does it when "
            + "the application stops reading for about 10 seconds or more: read the rows without long pauses, or remove "
            + "Streaming=true from the connection string.";
        return inner is null ? new HranaException(Message) { Interrupted = true } : new HranaException(Message, inner) { Interrupted = true };
    }

    private Entry Accept(ReadOnlyMemory<byte> line)
    {
        if (line.Span.Trim(" \r"u8).IsEmpty)
        {
            return Entry.Other;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(HranaResponseBody.ValidUtf8(line));
        }
        catch (JsonException ex)
        {
            throw HranaHttpClient.Malformed("a line of the cursor is not valid JSON.", ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw HranaHttpClient.Malformed("a line of the cursor is not a JSON object.");
            }

            if (_first)
            {
                _first = false;
                _baton = root.TryGetProperty("baton"u8, out var baton) && baton.ValueKind == JsonValueKind.String ? baton.GetString() : null;
                if (_client.ReadBaseUrl(root, out _streamUri) is not null)
                {
                    _baton = null; // it is only needed to close the stream, which expires by itself
                }

                return Entry.Other;
            }

            var type = root.TryGetProperty("type"u8, out var typeElement) && typeElement.ValueKind == JsonValueKind.String
                ? typeElement
                : throw HranaHttpClient.Malformed("a line of the cursor has no type.");
            if (type.ValueEquals("step_begin"u8))
            {
                _queryStarted |= root.TryGetProperty("step"u8, out var step) && step.TryGetInt32(out var index) && index == QueryStep;
            }

            if (!_queryStarted && (type.ValueEquals("step_begin"u8) || type.ValueEquals("row"u8) || type.ValueEquals("step_end"u8)))
            {
                return Entry.Other;
            }

            if (type.ValueEquals("row"u8))
            {
                Row = root.TryGetProperty("row"u8, out var row)
                    ? HranaHttpClient.DecodeRow(row)
                    : throw HranaHttpClient.Malformed("a row of the cursor has no values.");
                return Entry.Row;
            }

            if (type.ValueEquals("step_begin"u8))
            {
                var header = HranaHttpClient.ParseStatementResult(root);
                (Columns, DeclaredTypes) = (header.Columns, header.DeclaredTypes ?? []);
                return Entry.Begin;
            }

            if (type.ValueEquals("step_end"u8))
            {
                return Entry.End;
            }

            if (type.ValueEquals("step_error"u8) || type.ValueEquals("error"u8))
            {
                var (message, code) = root.TryGetProperty("error"u8, out var error) ? HranaHttpClient.ReadError(error) : ("unknown cursor error", null);
                throw new HranaException($"Hrana error: {message}", code);
            }

            return Entry.Other; // "replication_index", and what a newer server may add
        }
    }

    // Keeps the first error: every later read reports it instead of the end of the result.
    private Exception Fail(Exception exception)
    {
        // The read that failed could still write into the buffer, which then does not go back to the pool.
        _bufferLost |= _reading;
        _reading = false;
        _failure ??= exception;
        TursoTracing.Fail(_activity, exception);
        Dispose();
        return exception;
    }

    /// <summary>
    /// The connection is closing. A reader that is still open must not hold an HTTP connection, and its next read must
    /// say what happened.
    /// </summary>
    public void ConnectionClosed()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _failure ??= new InvalidOperationException("The connection was closed while its reader was still open.");
            Dispose();
        }
    }

    /// <summary>Ends the cursor, also before the last row. The stream on the server is closed without waiting for the answer.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_reading)
        {
            _execution.Cancel(); // another thread is reading, and may still write into the buffer
        }
        else if (!_bufferLost)
        {
            _buffer.Dispose();
        }

        _response.Dispose();
        EndTrace();
        _client.CursorEnded(this, _baton, _streamUri);
    }
}
