using System.Buffers;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace EfTurso.Client;

/// <summary>
/// Minimal HTTP client for the Hrana protocol (v3) over HTTP (<c>POST /v3/pipeline</c>).
///
/// Stream lifecycle: the server returns a <c>baton</c> token that must be echoed back on the next
/// request. The baton changes on every response while the stream stays open (generation counter),
/// so it is captured from each response and reused automatically. A null baton means the stream
/// is closed and the next request opens a new one.
///
/// There is no fallback to <c>/v2/pipeline</c> for a server without version 3 (#161): the check that a transaction is
/// still open (#149) exists only in version 3, and a transaction must not lose it depending on the server.
/// </summary>
internal sealed class HranaHttpClient : ITursoClient
{
    // One HttpClient per server (and connection lifetime), shared by every connection to it. The token is NOT part of
    // the key: it is set on each request, so rotating tokens neither grows this dictionary nor keeps old secrets in
    // memory.
    private static readonly ConcurrentDictionary<(string Url, TimeSpan Lifetime, TimeSpan ConnectTimeout), HttpClient> _sharedHttpClients = new();

    /// <summary>The largest response body the client reads when the connection string sets no <c>MaxResponseSize</c>: 64 MiB.</summary>
    internal const int DefaultMaxResponseSize = 64 * 1024 * 1024;

    /// <summary>
    /// How long a pooled connection is reused before it is closed and re-resolved, so DNS changes (failover, a moved
    /// endpoint) are picked up. Used when the connection string sets no <c>ConnectionLifetime</c>.
    /// </summary>
    internal static readonly TimeSpan DefaultConnectionLifetime = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long one request may take when the caller gives no timeout. It was the fixed
    /// <c>HttpClient.Timeout</c> of the shared client before the timeout became per request.
    /// </summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(100);

    private readonly HttpClient _httpClient;

    // Absolute when the client knows its server (the request then does not depend on the BaseAddress of a client the
    // application provided); relative for the test seam, whose HttpClient carries the address.
    private readonly Uri? _pipelineUri;

    private Uri PipelineUri => _pipelineUri ?? new Uri("/v3/pipeline", UriKind.Relative);

    private Uri CursorUri => _pipelineUri is null ? new Uri("/v3/cursor", UriKind.Relative) : new Uri(_pipelineUri, "cursor");

    // The cursors that are still open, to end them with the client.
    private readonly ConcurrentDictionary<HranaCursor, bool> _cursors = new();

    // Where the server asked to send the next requests of the open stream (the base_url of a response, #144), or null
    // for the configured server. It belongs to the stream of _baton: a new stream starts from the configured server.
    private Uri? _streamUri;

    private Uri StreamUri => _baton is null ? PipelineUri : _streamUri ?? PipelineUri;

    // True for the HttpClient the provider owns (its SocketsHttpHandler supports HttpClient.Send). A client the
    // application provides may have a handler that only implements SendAsync (HttpMessageHandler.Send then throws
    // NotSupportedException), so the synchronous calls go through the async path for it.
    private readonly bool _syncSend;
    private readonly string? _token;
    private readonly int _maxResponseSize;

    internal int MaxResponseSize => _maxResponseSize;

    // Guards the read-send-write sequence around _baton: without it, two overlapping pipeline
    // calls on the same instance could both read the same baton before either writes the new one,
    // sending a now-stale token twice and getting "stream not found: generation mismatch" back from
    // the server. A DbConnection is not meant to be driven concurrently, but this makes the client
    // safe (and simply sequences requests, at negligible cost) even if something upstream does.
    private readonly SemaphoreSlim _streamLock = new(1, 1);
    private string? _baton;

    // Set when a request fails while a transaction stream is open, or when the server closes that stream or no longer
    // has the transaction on it: the transaction is lost, so further statements must not silently run outside it.
    // Cleared when the transaction ends.
    private bool _broken;
    // 0 or 1, read and written with Volatile/Interlocked: Dispose can run on another thread than a request.
    private int _disposed;

    // True while a transaction is open: its statements must share one server-side stream, so the stream is kept open
    // between requests. Outside a transaction every pipeline ends with a "close" request, which costs no extra round
    // trip and frees the stream on the server at once instead of leaving it to expire.
    private volatile bool _keepStreamOpen;

    /// <summary>How long the best-effort <c>close</c> sent when the client is disposed may take.</summary>
    internal static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    // True from the start of a transaction until its BEGIN has gone to the server. The BEGIN is not sent by itself:
    // it travels at the head of the first request of the transaction (see BuildRequestBody), which saves a round trip,
    // and a transaction that never runs a statement sends nothing at all.
    private volatile bool _beginPending;

    /// <summary>
    /// A transaction is starting: keeps the stream open across requests and puts the <c>BEGIN</c> in front of the next
    /// request instead of sending it now. See <see cref="EndTransactionStream"/>.
    /// </summary>
    public void BeginTransactionStream()
    {
        _keepStreamOpen = true;
        _beginPending = true;
    }

    /// <summary>
    /// Starts a transaction that takes the write lock at once (#245). Unlike the plain <c>BEGIN</c>, this one is sent by
    /// itself and its answer is checked before anything else: the server can well refuse it, because another connection
    /// writes, and the statements after it in the same request would then run outside the transaction and be saved.
    /// </summary>
    public void BeginImmediate(CancellationToken cancellationToken = default)
    {
        if (!_syncSend)
        {
            BeginImmediateAsync(cancellationToken).GetAwaiter().GetResult();
            return;
        }

        _keepStreamOpen = true;
        try
        {
            Send(BeginImmediateRequest, ParseExecuteResult, timeout: null, cancellationToken);
        }
        catch
        {
            EndTransactionStream();
            TryAbsorbRollback(CancellationToken.None);
            throw;
        }
    }

    /// <summary>The asynchronous twin of <see cref="BeginImmediate"/>.</summary>
    public async Task BeginImmediateAsync(CancellationToken cancellationToken = default)
    {
        _keepStreamOpen = true;
        try
        {
            await SendAsync(BeginImmediateRequest, ParseExecuteResult, timeout: null, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            EndTransactionStream();
            await TryAbsorbRollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static readonly HranaRequest BeginImmediateRequest = new([new HranaBatchStatement("BEGIN IMMEDIATE")], HranaRequestKind.BeginImmediate);

    /// <summary>
    /// Whether the <c>BEGIN</c> of the current transaction has not been sent yet, because no statement has run in it.
    /// Committing, rolling back or abandoning such a transaction needs no request.
    /// </summary>
    public bool BeginPending => _beginPending;

    /// <summary>
    /// The transaction is over (committed, rolled back or abandoned): requests close their stream again. If its last
    /// request failed, a ROLLBACK included, there is no transaction left to protect, so the connection can go on.
    /// </summary>
    public void EndTransactionStream()
    {
        _keepStreamOpen = false;
        _beginPending = false;
        _broken = false;
    }

    private static HttpClient GetOrCreateHttpClient(string serverUrl, TimeSpan connectionLifetime, TimeSpan connectTimeout)
    {
        var baseUri = ValidateServerUrl(serverUrl);
        return _sharedHttpClients.GetOrAdd((baseUri.AbsoluteUri, connectionLifetime, connectTimeout), k => new HttpClient(
            new SocketsHttpHandler
            {
                PooledConnectionLifetime = k.Lifetime,
                ConnectTimeout = k.ConnectTimeout,
                // Results in JSON repeat a lot and compress well. The handler decompresses while the body is read,
                // so MaxResponseSize still limits the decompressed size. All includes Zstandard from .NET 11.
                AutomaticDecompression = DecompressionMethods.All,
            },
            disposeHandler: true)
        {
            BaseAddress = new Uri(k.Url.TrimEnd('/')),
            // The client is shared by every connection to the same server, so a timeout set here would be
            // the same for all of them. The timeout is per request instead (see PostPipelineAsync).
            Timeout = Timeout.InfiniteTimeSpan,
        });
    }

    /// <summary>
    /// Normalizes <c>libsql://</c> and <c>turso://</c> to <c>https://</c> and rejects anything that could send the bearer
    /// token in clear text: only <c>https</c> is accepted, plus <c>http</c> for loopback hosts (a local
    /// <c>sqld</c>). Malformed URLs and URLs carrying user info are rejected too.
    /// </summary>
    private static Uri ValidateServerUrl(string serverUrl)
        => CheckServerUrl(serverUrl, out var uri) is { } problem ? throw new ArgumentException(problem, nameof(serverUrl)) : uri;

    // What the dashboard and the CLI of Turso write: turso:// is for the databases of the new engine.
    private const string TursoDatabaseScheme = "turso://";

    private static readonly string[] TursoSchemes = ["libsql://", TursoDatabaseScheme];

    // The rules of ValidateServerUrl: what is wrong with the URL, or null when it can be used.
    private static string? CheckServerUrl(string? serverUrl, out Uri uri)
    {
        var url = serverUrl ?? string.Empty;
        foreach (var scheme in TursoSchemes)
        {
            if (url.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url[scheme.Length..];
                break;
            }
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out uri!))
        {
            return "The server URL is not a valid absolute URL.";
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return "The server URL must not contain user info.";
        }

        return uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            ? null
            : $"Unsupported scheme '{uri.Scheme}': use https (http is only allowed for loopback hosts).";
    }

    private static Uri PipelineUriOf(Uri baseUri) => new(new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/"), "v3/pipeline");

    /// <param name="serverUrl">The server URL (validated).</param>
    /// <param name="token">The bearer token, sent with every request.</param>
    /// <param name="maxResponseSize">The largest response body to read, in bytes; <see langword="null"/> for <see cref="DefaultMaxResponseSize"/>.</param>
    /// <param name="connectionLifetime">How long a pooled connection lives; <see langword="null"/> for <see cref="DefaultConnectionLifetime"/>, <see cref="TimeSpan.Zero"/> for no limit.</param>
    /// <param name="connectTimeout">How long opening a TCP/TLS connection may take; <see langword="null"/> or <see cref="TimeSpan.Zero"/> for no limit of its own (the command timeout still applies).</param>
    public HranaHttpClient(string serverUrl, string? token = null, int? maxResponseSize = null, TimeSpan? connectionLifetime = null, TimeSpan? connectTimeout = null)
    {
        var lifetime = connectionLifetime ?? DefaultConnectionLifetime;
        if (lifetime < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(connectionLifetime), "The connection lifetime must not be negative.");
        }

        var connect = connectTimeout ?? TimeSpan.Zero;
        if (connect < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(connectTimeout), "The connect timeout must not be negative.");
        }

        _syncSend = true;
        _httpClient = GetOrCreateHttpClient(serverUrl, lifetime == TimeSpan.Zero ? Timeout.InfiniteTimeSpan : lifetime, connect == TimeSpan.Zero ? Timeout.InfiniteTimeSpan : connect);
        _token = token;
        _maxResponseSize = ValidateMaxResponseSize(maxResponseSize);
    }

    /// <summary>
    /// Uses an <see cref="HttpClient"/> that the application owns (for example one from <c>IHttpClientFactory</c>).
    /// The client is never disposed, and its handler, <see cref="HttpClient.Timeout"/> and base address are left as the
    /// application set them: the requests go to <paramref name="serverUrl"/> with an absolute URI. The per-command
    /// timeout and cancellation work as with the shared client, and <paramref name="maxResponseSize"/> still applies.
    /// </summary>
    public HranaHttpClient(string serverUrl, HttpClient httpClient, string? token = null, int? maxResponseSize = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        var baseUri = ValidateServerUrl(serverUrl);
        _pipelineUri = PipelineUriOf(baseUri);
        _httpClient = httpClient;
        _token = token;
        _maxResponseSize = ValidateMaxResponseSize(maxResponseSize);
    }

    /// <summary>Test seam: uses a caller-supplied <see cref="HttpClient"/> instead of the shared cache.</summary>
    internal HranaHttpClient(HttpClient httpClient, string? token = null, int? maxResponseSize = null)
    {
        _httpClient = httpClient;
        _token = token;
        _maxResponseSize = ValidateMaxResponseSize(maxResponseSize);
    }

    /// <summary>
    /// What a stream that can write says about the foreign keys: on, off, or nothing, which leaves the choice to the
    /// server (the default). libSQL enforces them by itself, so nothing is sent to it (#330).
    /// </summary>
    public bool? ForeignKeys { get; set; }

    /// <summary>Whether the address says that the server runs the new engine of Turso.</summary>
    public static bool IsTursoDatabaseUrl(string serverUrl) => serverUrl.StartsWith(TursoDatabaseScheme, StringComparison.OrdinalIgnoreCase);

    private static int ValidateMaxResponseSize(int? value)
        => value is null ? DefaultMaxResponseSize
            : value > 0 ? value.Value
            : throw new ArgumentOutOfRangeException(nameof(value), "The maximum response size must be greater than zero.");

    /// <summary>The number of shared <see cref="HttpClient"/> instances alive (tests only).</summary>
    internal static int SharedClientCount => _sharedHttpClients.Count;

    /// <summary>The number of shared clients for one server URL, whatever their settings (tests only: unlike the total, it is not changed by tests running in parallel against other servers).</summary>
    internal static int SharedClientCountFor(string serverUrl)
    {
        var url = ValidateServerUrl(serverUrl).AbsoluteUri;
        return _sharedHttpClients.Keys.Count(k => k.Url == url);
    }

    // Reads at most _maxResponseSize bytes: a faulty or malicious server cannot make the client allocate more.
    // The body is not disposed when the read fails: a cancelled read might still be writing into the buffer, which then
    // must not go back to the pool.
    private async Task<HranaResponseBody> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > _maxResponseSize)
        {
            throw ResponseTooLarge();
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var body = new HranaResponseBody();
        int read;
        try
        {
            while ((read = await stream.ReadAsync(body.GetFreeSpace(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                AcceptRead(body, read);
            }
        }
        catch (Exception ex) when (IsCorruptCompression(ex))
        {
            ThrowIfBodyIsNeeded(response, ex);
        }

        return body;
    }

    // What the decompression streams of .NET throw for a body that is not in the format its Content-Encoding says
    // (a faulty proxy, for example): InvalidDataException, but InvalidOperationException for brotli.
    internal static bool IsCorruptCompression(Exception ex)
        => ex is InvalidDataException or (InvalidOperationException and not ObjectDisposedException);

    // An error status says enough without its body: it is reported as usual, so that a 503 is still retried.
    private static void ThrowIfBodyIsNeeded(HttpResponseMessage response, Exception ex)
    {
        if (response.IsSuccessStatusCode)
        {
            throw Malformed("the body cannot be decompressed.", ex);
        }
    }

    private void AcceptRead(HranaResponseBody body, int read)
    {
        if (read > _maxResponseSize - body.Length)
        {
            throw ResponseTooLarge();
        }

        body.Advance(read);
    }

    // The synchronous twin of ReadBodyAsync, with the same size limit.
    private HranaResponseBody ReadBody(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } declared && declared > _maxResponseSize)
        {
            throw ResponseTooLarge();
        }

        using var stream = response.Content.ReadAsStream(cancellationToken);
        var body = new HranaResponseBody();
        int read;
        try
        {
            while ((read = stream.Read(body.GetFreeSpace().Span)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AcceptRead(body, read);
            }
        }
        catch (Exception ex) when (IsCorruptCompression(ex))
        {
            ThrowIfBodyIsNeeded(response, ex);
        }

        return body;
    }

    internal HranaException ResponseTooLarge()
        => new($"The server response is larger than the limit of {_maxResponseSize} bytes (connection string key MaxResponseSize).");

    /// <summary>
    /// Executes one statement and returns its parsed result. With the client the provider owns this is a real
    /// synchronous request (<see cref="HttpClient.Send(HttpRequestMessage)"/>): the calling thread waits, but no
    /// thread-pool thread is blocked on a hidden async operation and a synchronization context cannot deadlock it.
    /// With an <see cref="HttpClient"/> provided by the application it runs the async path and waits for it, because
    /// the application's handlers may not support synchronous sends.
    /// </summary>
    public HranaExecuteResult ExecuteStmt(
        string sql,
        IReadOnlyList<HranaValue>? args = null,
        IReadOnlyList<NamedArg>? namedArgs = null,
        bool wantRows = false,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (!_syncSend)
        {
            return ExecuteStmtAsync(sql, args, namedArgs, wantRows, timeout, cancellationToken).GetAwaiter().GetResult();
        }

        var request = BuildExecuteRequest(sql, args, namedArgs, wantRows);
        if (IsRollback(sql) && TryAbsorbRollback(cancellationToken))
        {
            return new HranaExecuteResult([], [], [], 0, null);
        }

        return Send(request, ParseExecuteResult, timeout, cancellationToken);
    }

    private static HranaRequest BuildExecuteRequest(
        string sql,
        IReadOnlyList<HranaValue>? args,
        IReadOnlyList<NamedArg>? namedArgs,
        bool wantRows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        return new HranaRequest([new HranaBatchStatement(sql, args, namedArgs, wantRows)], HranaRequestKind.Execute);
    }

    /// <summary>Executes one statement asynchronously and returns its parsed result.</summary>
    public async Task<HranaExecuteResult> ExecuteStmtAsync(
        string sql,
        IReadOnlyList<HranaValue>? args = null,
        IReadOnlyList<NamedArg>? namedArgs = null,
        bool wantRows = false,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var request = BuildExecuteRequest(sql, args, namedArgs, wantRows);

        if (IsRollback(sql) && await TryAbsorbRollbackAsync(cancellationToken).ConfigureAwait(false))
        {
            return new HranaExecuteResult([], [], [], 0, null);
        }

        return await SendAsync(request, ParseExecuteResult, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes several statements as a single <c>/v3/pipeline</c> HTTP call, i.e. on the same
    /// underlying libSQL session and in one round trip. Outside a transaction every call closes its stream, so
    /// statements that depend on session state (<c>PRAGMA foreign_keys = OFF</c>, ...) belong in one
    /// <see cref="ExecuteBatchAsync"/> call, not in separate <see cref="ExecuteStmtAsync"/> calls. During a
    /// transaction the stream stays open and the response <c>baton</c> ties the separate calls together,
    /// statements that return rows included (verified on Turso Cloud, #148).
    ///
    /// Unlike <see cref="ExecuteStmtAsync"/>, a failing statement does not stop the batch or throw —
    /// Hrana keeps executing the remaining requests in the pipeline regardless of earlier errors, so
    /// every statement gets its own <see cref="HranaStatementOutcome"/> to inspect.
    /// </summary>
    public async Task<IReadOnlyList<HranaStatementOutcome>> ExecuteBatchAsync(
        IReadOnlyList<HranaBatchStatement> statements,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(statements);
        foreach (var statement in statements)
        {
            ArgumentNullException.ThrowIfNull(statement, nameof(statements));
            ArgumentException.ThrowIfNullOrWhiteSpace(statement.Sql, nameof(statements));
        }

        if (statements.Count == 0)
        {
            return Array.Empty<HranaStatementOutcome>();
        }

        return await SendAsync(
            new HranaRequest(statements, HranaRequestKind.Execute),
            response => ParseBatchResult(response, statements.Count),
            timeout,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes the statements in order and stops at the first failure. Synchronous like
    /// <see cref="ExecuteStmt"/>: a real synchronous request with the client the provider owns.
    /// </summary>
    public IReadOnlyList<HranaExecuteResult> ExecuteChain(
        IReadOnlyList<HranaBatchStatement> statements,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (!_syncSend)
        {
            return ExecuteChainAsync(statements, timeout, cancellationToken).GetAwaiter().GetResult();
        }

        return BuildChainRequest(statements) is not { } request
            ? Array.Empty<HranaExecuteResult>()
            : Send(request, response => ParseChainResult(response, statements.Count), timeout, cancellationToken);
    }

    /// <summary>
    /// Executes the statements in order with ONE Hrana <c>batch</c> request: each step carries the condition "the
    /// previous step succeeded", so after a failing statement the server skips all the following ones. That is the
    /// semantics of an ADO.NET <c>DbBatch</c> (stop at the first error) in a single round trip, which
    /// <see cref="ExecuteBatchAsync"/> cannot give: its pipeline keeps executing after a failure.
    /// </summary>
    /// <returns>One result per statement, in order, when every statement succeeded.</returns>
    /// <exception cref="HranaException">
    /// A statement failed (the message names its index; <see cref="HranaException.HranaCode"/> is the server code), or
    /// the whole request was rejected, for example because a statement does not parse: then the statements before it may or may not have run (a local sqld rejects everything first, Turso Cloud does not).
    /// </exception>
    public async Task<IReadOnlyList<HranaExecuteResult>> ExecuteChainAsync(
        IReadOnlyList<HranaBatchStatement> statements,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (BuildChainRequest(statements) is not { } request)
        {
            return Array.Empty<HranaExecuteResult>();
        }

        return await SendAsync(request, response => ParseChainResult(response, statements.Count), timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes the statements in a transaction that begins and ends in the same request (#275). The server commits only
    /// if every statement succeeded, and every one marked in <paramref name="rowChecks"/> changed exactly one row;
    /// otherwise it rolls everything back. Not for a connection with an open transaction.
    /// </summary>
    /// <returns>One result per statement, or null when a statement did not change one row: nothing was saved.</returns>
    /// <exception cref="HranaException">A statement or the <c>COMMIT</c> failed: nothing was saved.</exception>
    public IReadOnlyList<HranaExecuteResult>? ExecuteAtomic(
        IReadOnlyList<HranaBatchStatement> statements,
        IReadOnlyList<bool> rowChecks,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
        => _syncSend
            ? Send(BuildAtomicRequest(statements, rowChecks), response => ParseAtomicResult(response, rowChecks), timeout, cancellationToken)
            : ExecuteAtomicAsync(statements, rowChecks, timeout, cancellationToken).GetAwaiter().GetResult();

    /// <summary>The asynchronous twin of <see cref="ExecuteAtomic"/>.</summary>
    public async Task<IReadOnlyList<HranaExecuteResult>?> ExecuteAtomicAsync(
        IReadOnlyList<HranaBatchStatement> statements,
        IReadOnlyList<bool> rowChecks,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
        => await SendAsync(
            BuildAtomicRequest(statements, rowChecks), response => ParseAtomicResult(response, rowChecks), timeout, cancellationToken).ConfigureAwait(false);

    private HranaRequest BuildAtomicRequest(IReadOnlyList<HranaBatchStatement> statements, IReadOnlyList<bool> rowChecks)
    {
        if (_keepStreamOpen)
        {
            throw new InvalidOperationException("The connection already has a transaction.");
        }

        ArgumentOutOfRangeException.ThrowIfNotEqual(rowChecks.Count, statements.Count);
        return new HranaRequest(statements, HranaRequestKind.Atomic, rowChecks);
    }

    // The one batch request of a chain, or null for no statements.
    private static HranaRequest? BuildChainRequest(IReadOnlyList<HranaBatchStatement> statements)
    {
        ArgumentNullException.ThrowIfNull(statements);
        foreach (var statement in statements)
        {
            ArgumentNullException.ThrowIfNull(statement, nameof(statements));
            ArgumentException.ThrowIfNullOrWhiteSpace(statement.Sql, nameof(statements));
        }

        return statements.Count == 0 ? null : new HranaRequest(statements, HranaRequestKind.Chain);
    }

    /// <summary>
    /// Executes a script, a text with several statements, with one Hrana <c>sequence</c> request: the server splits the
    /// text, runs the statements in order and stops at the first failure. It takes no parameters and returns nothing,
    /// neither rows nor counts. Synchronous like <see cref="ExecuteStmt"/>.
    /// </summary>
    public void ExecuteSequence(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (!_syncSend)
        {
            ExecuteSequenceAsync(sql, timeout, cancellationToken).GetAwaiter().GetResult();
            return;
        }

        Send(BuildTextRequest(sql, HranaRequestKind.Sequence), CheckSequenceResult, timeout, cancellationToken);
    }

    /// <summary>The asynchronous twin of <see cref="ExecuteSequence"/>.</summary>
    public async Task ExecuteSequenceAsync(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => await SendAsync(BuildTextRequest(sql, HranaRequestKind.Sequence), CheckSequenceResult, timeout, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Asks the server for the columns a statement would return, with a Hrana <c>describe</c> request: the statement is
    /// parsed and not run. The result has no rows. Synchronous like <see cref="ExecuteStmt"/>.
    /// </summary>
    public HranaExecuteResult Describe(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => _syncSend
            ? Send(BuildTextRequest(sql, HranaRequestKind.Describe), ParseDescribeResult, timeout, cancellationToken)
            : DescribeAsync(sql, timeout, cancellationToken).GetAwaiter().GetResult();

    /// <summary>The asynchronous twin of <see cref="Describe"/>.</summary>
    public async Task<HranaExecuteResult> DescribeAsync(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => await SendAsync(BuildTextRequest(sql, HranaRequestKind.Describe), ParseDescribeResult, timeout, cancellationToken).ConfigureAwait(false);

    // The requests that are only a SQL text, without parameters.
    private static HranaRequest BuildTextRequest(string sql, HranaRequestKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        return new HranaRequest([new HranaBatchStatement(sql)], kind);
    }

    /// <summary>
    /// Sends a request and parses its answer, inside one span (#130). The parsing is part of it because the error of a
    /// statement arrives with HTTP 200, so only the parser finds it.
    /// </summary>
    private async Task<T> SendAsync<T>(HranaRequest request, Func<PipelineResponse, T> parse, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        using var activity = TursoTracing.Start(request);
        try
        {
            return parse(await PostPipelineAsync(request, timeout, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            TursoTracing.Fail(activity, ex);
            throw;
        }
    }

    /// <summary>The synchronous twin of <see cref="SendAsync"/>.</summary>
    private T Send<T>(HranaRequest request, Func<PipelineResponse, T> parse, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        using var activity = TursoTracing.Start(request);
        try
        {
            return parse(PostPipeline(request, timeout, cancellationToken));
        }
        catch (Exception ex)
        {
            TursoTracing.Fail(activity, ex);
            throw;
        }
    }

    /// <summary>
    /// Sends one <c>/v3/pipeline</c> call. Reading <see cref="_baton"/> into the outgoing request,
    /// awaiting the HTTP round trip, and writing back the response's baton all happen while holding
    /// <see cref="_streamLock"/>, so two calls on the same instance can never interleave and race on
    /// the stream token (see the field's comment).
    /// </summary>
    private async Task<PipelineResponse> PostPipelineAsync(HranaRequest request, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        var limit = ResolveTimeout(timeout);
        using var linked = LinkTimeout(limit, cancellationToken);

        try
        {
            return await PostPipelineCoreAsync(request, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && linked.IsCancellationRequested)
        {
            throw TimedOut(limit, ex);
        }
    }

    /// <summary>The synchronous twin of <see cref="PostPipelineAsync"/>: same timeout, lock and error handling.</summary>
    private PipelineResponse PostPipeline(HranaRequest request, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        var limit = ResolveTimeout(timeout);
        using var linked = LinkTimeout(limit, cancellationToken);

        try
        {
            return PostPipelineCore(request, linked.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && linked.IsCancellationRequested)
        {
            throw TimedOut(limit, ex);
        }
    }

    private static TimeSpan ResolveTimeout(TimeSpan? timeout)
    {
        var limit = timeout ?? DefaultTimeout;
        if (limit != Timeout.InfiniteTimeSpan && limit < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must not be negative.");
        }

        return limit;
    }

    // The timeout covers the whole call, waiting for the stream lock included. It cancels a token linked to
    // the caller's: if only that linked token fired, the time ran out (TimeoutException, which the retry
    // strategy treats as transient); if the caller's token fired (user cancellation, command.Cancel()), the
    // OperationCanceledException goes through untouched and is never retried.
    private static CancellationTokenSource LinkTimeout(TimeSpan limit, CancellationToken cancellationToken)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (limit != Timeout.InfiniteTimeSpan)
        {
            linked.CancelAfter(limit);
        }

        return linked;
    }

    internal static TimeoutException TimedOut(TimeSpan limit, OperationCanceledException inner)
        => new($"The request to the server did not complete within {limit.TotalSeconds:0.###} seconds.", inner);

    private async Task<PipelineResponse> PostPipelineCoreAsync(HranaRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _streamLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var content = BuildRequestBody(request, out var added);
            try
            {
                using var message = CreateMessage(content);
                using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                return AcceptResponse(response, body, added, request);
            }
            catch
            {
                MarkStreamUnknown();
                throw;
            }
        }
        finally
        {
            _streamLock.Release();
        }
    }

    private PipelineResponse PostPipelineCore(HranaRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _streamLock.Wait(cancellationToken);
        try
        {
            var content = BuildRequestBody(request, out var added);
            try
            {
                using var message = CreateMessage(content);
                using var response = _httpClient.Send(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                var body = ReadBody(response, cancellationToken);
                return AcceptResponse(response, body, added, request);
            }
            catch
            {
                MarkStreamUnknown();
                throw;
            }
        }
        finally
        {
            _streamLock.Release();
        }
    }

    // The next three run while holding _streamLock, and are shared by the async and the sync path.

    /// <summary>
    /// The requests the client added to the ones of the caller, whose results are not the caller's: at the head the
    /// foreign keys of a new stream that can write and the deferred <c>BEGIN</c>, in this order, and
    /// <c>get_autocommit</c> at the end of a request that must leave the transaction open.
    /// </summary>
    private readonly record struct AddedRequests(bool ForeignKeys, bool Begin, bool AutocommitCheck)
    {
        /// <summary>How many results at the head of the answer are not the caller's.</summary>
        public int Skip => (ForeignKeys ? 1 : 0) + (Begin ? 1 : 0);
    }

    /// <summary>How the answer to a request shows that the transaction it belongs to is gone.</summary>
    private enum TransactionLoss
    {
        None,

        /// <summary>No baton: the server closed the stream, and the transaction with it.</summary>
        StreamClosed,

        /// <summary>The stream is alive, but the server does not confirm that a transaction is open on it.</summary>
        NotInTransaction,
    }

    /// <summary>
    /// The body of a pipeline answer, the requests the client added to it, and whether it shows that the open
    /// transaction is gone: see <see cref="ThrowIfTransactionLost"/>. Whoever parses the results disposes it, which
    /// releases the parsed document.
    /// </summary>
    private readonly record struct PipelineResponse(HranaResponseBody Body, AddedRequests Added, TransactionLoss Loss) : IDisposable
    {
        public JsonElement Root => Body.Root;

        public void Dispose() => Body.Dispose();
    }

    // The request JSON: at the head the foreign keys, when the request opens a new stream and can write, and the BEGIN of
    // a transaction that has not started on the server yet; the close request when no transaction needs the stream, and the current
    // baton. Inside a transaction the last request asks whether it is still open (#149): it travels in the same HTTP
    // call, so it costs no round trip. A COMMIT or a ROLLBACK ends the transaction, so it carries the close (#274). The
    // server closes the stream even if the COMMIT failed, and rolls the transaction back.
    private byte[] BuildRequestBody(HranaRequest request, out AddedRequests added)
    {
        ThrowIfBroken();
        added = new AddedRequests(
            ForeignKeys: ForeignKeys is not null && _baton is null && NeedsForeignKeys(request),
            Begin: _beginPending,
            AutocommitCheck: _keepStreamOpen && !EndsTransaction(request));
        return HranaRequestWriter.Write(
            _baton, request, added.ForeignKeys ? ForeignKeys : null, added.Begin, added.AutocommitCheck ? HranaTrailer.AutocommitCheck : HranaTrailer.Close);
    }

    // On Turso Cloud, a database of the new engine at times takes about 600 ms instead of 40 for the request that comes
    // after one with the PRAGMA (#327), so a request that only reads goes without it. A transaction may write later, and a script is
    // not looked into: both always have it. The server refuses a second statement hidden after a query.
    private bool NeedsForeignKeys(HranaRequest request)
    {
        if (_keepStreamOpen)
        {
            return true;
        }

        switch (request.Kind)
        {
            case HranaRequestKind.Describe:
                return false; // the statement is not run
            case HranaRequestKind.Execute or HranaRequestKind.Chain:
                foreach (var statement in request.Statements)
                {
                    if (SqlStatementSplitter.NeedsForeignKeys(statement.Sql))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return true;
        }
    }

    private void ThrowIfBroken()
    {
        if (_broken)
        {
            throw new InvalidOperationException(
                "The transaction stream was lost after a failed request; roll back or close the connection before running more statements.");
        }
    }

    private HttpRequestMessage CreateMessage(byte[] json, Uri? uri = null)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, uri ?? StreamUri)
        {
            Content = new ByteArrayContent(json) { Headers = { ContentType = new MediaTypeHeaderValue("application/json", "utf-8") } },
        };
        if (!string.IsNullOrEmpty(_token))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        return message;
    }

    // Checks the status, keeps the baton of the response and checks that what the client put at the head worked. Takes over the body: it goes into the answer, or is released when the answer is refused.
    private PipelineResponse AcceptResponse(HttpResponseMessage response, HranaResponseBody body, AddedRequests added, HranaRequest request)
    {
        try
        {
            return new PipelineResponse(body, added, CheckResponse(response, body, added, request));
        }
        catch
        {
            body.Dispose();
            throw;
        }
    }

    private static HranaException HttpError(HttpResponseMessage response, HranaResponseBody body, bool transactionRolledBack = false)
    {
        var text = body.Text;
        return new HranaException(
            $"Hrana HTTP {(int)response.StatusCode}: {ExtractHttpError(text)}",
            (int)response.StatusCode,
            text,
            ReadRetryAfter(response.Headers.RetryAfter))
        {
            TransactionRolledBack = transactionRolledBack,
        };
    }

    // Returns whether a transaction that should still be open is gone.
    private TransactionLoss CheckResponse(HttpResponseMessage response, HranaResponseBody body, AddedRequests added, HranaRequest request)
    {
        if (!response.IsSuccessStatusCode)
        {
            // _baton is still the one that was sent: a 404 to it means that the server no longer knows the stream
            // of the open transaction. Without a baton it means that there is no such database.
            throw HttpError(response, body, response.StatusCode == HttpStatusCode.NotFound && _keepStreamOpen && _baton is not null);
        }

        // The baton can change on every response while a stream stays open, and it becomes
        // null once the stream is closed (e.g. after COMMIT/ROLLBACK) - a response without
        // one counts as null too, so the next request opens a fresh stream.
        var root = ParseDocument(body);
        if (_baton is null)
        {
            _streamUri = null; // the request opened a new stream
        }

        _baton = root.TryGetProperty("baton", out var baton) && baton.ValueKind == JsonValueKind.String
            ? baton.GetString()
            : null;

        // The next request would run in autocommit mode, on a new stream (#160) or on this one (#149), so the client
        // refuses to send it.
        var loss = FindTransactionLoss(root, added, request);
        if (loss != TransactionLoss.None)
        {
            _broken = true;
            _baton = null;
        }

        if (added.Begin)
        {
            // The BEGIN reached the server whether it worked or not.
            _beginPending = false;
        }

        CheckAddedHead(root, added);

        if (_baton is not null && UpdateStreamUri(root) is { } problem)
        {
            if (_keepStreamOpen && !TransactionEnded(root, added, request))
            {
                throw Malformed("the base_url for the next requests of the transaction cannot be used. " + problem);
            }

            // No transaction needs this stream any more, and the statement may have worked: it must not be reported as
            // failed. The next request opens a new stream on the configured server.
            _baton = null;
        }

        return loss;
    }

    // Keeps the base_url of a response for the next requests of the stream; null means "the same as before". The token
    // goes there too, so it follows the rules of the configured server, and it cannot go from https to http. Any host
    // is accepted, as the protocol requires: the server that chose it already has the token. Returns what is wrong.
    private string? UpdateStreamUri(JsonElement root)
    {
        var problem = ReadBaseUrl(root, out var uri);
        _streamUri = uri ?? _streamUri;
        return problem;
    }

    /// <summary>The pipeline address in the <c>base_url</c> of an answer, if there is one. Returns what is wrong with it.</summary>
    internal string? ReadBaseUrl(JsonElement root, out Uri? pipelineUri)
    {
        pipelineUri = null;
        if (!root.TryGetProperty("base_url", out var baseUrl) || baseUrl.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (baseUrl.ValueKind != JsonValueKind.String)
        {
            return "It is not a string.";
        }

        if (CheckServerUrl(baseUrl.GetString(), out var uri) is { } problem)
        {
            return problem;
        }

        if (uri.Scheme == Uri.UriSchemeHttp && (_pipelineUri ?? _httpClient.BaseAddress)?.Scheme != Uri.UriSchemeHttp)
        {
            return "It uses http, but the connection uses https.";
        }

        pipelineUri = PipelineUriOf(uri);
        return null;
    }

    private TransactionLoss FindTransactionLoss(JsonElement root, AddedRequests added, HranaRequest request)
    {
        // A BEGIN IMMEDIATE that was refused: there was no transaction yet, so none is lost.
        if (!_keepStreamOpen || (request.Kind == HranaRequestKind.BeginImmediate && ResultAt(root, added.Skip) is { } first && ParseResultEntry(first).IsError))
        {
            return TransactionLoss.None;
        }

        if (_baton is null)
        {
            return TransactionEnded(root, added, request) ? TransactionLoss.None : TransactionLoss.StreamClosed;
        }

        return added.AutocommitCheck && !ConfirmsOpenTransaction(LastResult(root))
            ? TransactionLoss.NotInTransaction
            : TransactionLoss.None;
    }

    // Whether the request was a COMMIT or a ROLLBACK that worked: no transaction is left to lose. One that failed did
    // not end the transaction, so without a stream that transaction is lost like any other. Its result is not the last
    // one: the one of the close comes after it.
    private static bool TransactionEnded(JsonElement root, AddedRequests added, HranaRequest request)
        => EndsTransaction(request) && ResultAt(root, added.Skip + request.Statements.Count - 1) is { } result && !ParseResultEntry(result).IsError;

    // Whether the last statement is a COMMIT or a ROLLBACK.
    private static bool EndsTransaction(HranaRequest request)
        => request.Kind == HranaRequestKind.Execute && request.Statements[^1].Sql is var sql && (IsRollback(sql) || IsCommit(sql));

    private static JsonElement? ResultAt(JsonElement root, int index)
        => root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > index
            ? results[index]
            : null;

    private static JsonElement? LastResult(JsonElement root)
        => root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array && results.GetArrayLength() > 0
            ? results[results.GetArrayLength() - 1]
            : null;

    // Only an explicit "is_autocommit": false counts: an answer that says nothing must not pass for an open transaction.
    private static bool ConfirmsOpenTransaction(JsonElement? entry)
        => entry is { } result && IsResponseOfType(result, "get_autocommit")
            && result.GetProperty("response").TryGetProperty("is_autocommit", out var autocommit)
            && autocommit.ValueKind == JsonValueKind.False;

    // The exception for an error of a statement. SQLITE_BUSY together with a closed stream is how Turso Cloud reports
    // that it rolled back a transaction left idle for too long (#162). Neither of the two is enough alone: a busy
    // statement can leave the transaction open, and Added.Begin means that it began with this request.
    // With the transaction still open, SQLITE_BUSY means that another connection writes (#245). When it is lost instead,
    // the statements before this one may have been saved outside it, so running it again would not be safe.
    // A request with a transaction of its own (rolledBack) leaves nothing behind when it fails, so it is safe too.
    private static HranaException StatementError(
        string message, string? code, PipelineResponse response, (int Index, int Count)? failedStatement = null, bool rolledBack = false)
        => new(message, code)
        {
            FailedStatement = failedStatement,
            TransactionRolledBack = response is { Loss: TransactionLoss.StreamClosed, Added.Begin: false } && code == "SQLITE_BUSY",
            TransactionBusy = (rolledBack || response is { Loss: TransactionLoss.None, Added.AutocommitCheck: true }) && code == "SQLITE_BUSY",
        };

    // Called after the results have been parsed, so that an error of the server (a constraint, a transaction timeout)
    // is reported instead of its consequence. When there is none, the statements worked but their transaction is gone.
    private static void ThrowIfTransactionLost(PipelineResponse response)
    {
        switch (response.Loss)
        {
            case TransactionLoss.StreamClosed:
                throw new HranaException(
                    "The server closed the stream of the open transaction, so the transaction is lost: roll back and run it again.");

            // The check runs after the statements, so they may have been saved: no advice to simply run them again.
            case TransactionLoss.NotInTransaction:
                throw new HranaException(
                    "The server no longer has the transaction open, although it was not committed or rolled back through the connection. "
                    + "The statements of this request may have run outside it and been saved: roll back, then check the data before running them again.");
        }
    }

    // The results of what the client put at the head. If the BEGIN failed, the statements after it have already run
    // outside a transaction (a pipeline keeps going after an error): the failure is reported and the stream is marked
    // lost, so nothing more runs in a transaction that does not exist. If the foreign keys failed, the statements ran
    // without the check. Both only fail when the service itself is failing.
    private static void CheckAddedHead(JsonElement root, AddedRequests added)
    {
        for (var i = 0; i < added.Skip; i++)
        {
            if (ResultAt(root, i) is not { } result)
            {
                // Without a BEGIN the parser of the results reports what is missing.
                if (added.Begin)
                {
                    throw Malformed("the answer to BEGIN is missing.");
                }

                return;
            }

            var outcome = ParseResultEntry(result);
            if (outcome.IsError)
            {
                throw new HranaException($"Hrana error: {outcome.ErrorMessage}", outcome.HranaCode);
            }
        }
    }

    // The stream's state is unknown. Outside a transaction a fresh stream is harmless;
    // inside one, the transaction is gone and must not be continued silently.
    private void MarkStreamUnknown()
    {
        _broken |= _baton is not null;
        _baton = null;
    }

    private static bool IsRollback(string sql)
        => sql.AsSpan().Trim().Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase);

    private static bool IsCommit(string sql)
        => sql.AsSpan().Trim().Equals("COMMIT", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A ROLLBACK on a broken client has nothing left to undo (the server discards a lost stream and
    /// its transaction), so it is completed locally and the client becomes usable again.
    /// </summary>
    private async Task<bool> TryAbsorbRollbackAsync(CancellationToken cancellationToken)
    {
        await _streamLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wasBroken = _broken;
            _broken = false;
            return wasBroken;
        }
        finally
        {
            _streamLock.Release();
        }
    }

    private bool TryAbsorbRollback(CancellationToken cancellationToken)
    {
        _streamLock.Wait(cancellationToken);
        try
        {
            var wasBroken = _broken;
            _broken = false;
            return wasBroken;
        }
        finally
        {
            _streamLock.Release();
        }
    }

    /// <summary>Longest error text copied into <see cref="Exception.Message"/> of <see cref="HranaException"/>.</summary>
    internal const int MaxHttpErrorLength = 512;

    internal static string ExtractHttpError(string body)
    {
        var text = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                text = error.ValueKind == JsonValueKind.String ? error.GetString() ?? body : error.ToString();
            }
        }
        catch (JsonException)
        {
            // not JSON: use the raw body
        }
        return Sanitize(text);
    }

    // Messages end up in logs: keep them on one line and short. The full body stays available
    // on HranaException.ResponseBody.
    private static string Sanitize(string text)
    {
        var sb = new StringBuilder(Math.Min(text.Length, MaxHttpErrorLength + 3));
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            if (sb.Length >= MaxHttpErrorLength)
            {
                sb.Append("...");
                break;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// A malformed server response. The message never contains the response body (it can hold data); the
    /// underlying exception, when there is one, is kept as the inner exception.
    /// </summary>
    internal static HranaException Malformed(string detail, Exception? inner = null)
        => inner is null
            ? new HranaException($"Malformed Hrana response: {detail}")
            : new HranaException($"Malformed Hrana response: {detail}", inner);

    // Retry-After is either a number of seconds or an HTTP date; a date in the past means "no wait".
    internal static TimeSpan? ReadRetryAfter(RetryConditionHeaderValue? header)
    {
        if (header is null)
        {
            return null;
        }

        var delay = header.Delta ?? (header.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null);
        return delay is { } d && d > TimeSpan.Zero ? d : null;
    }

    /// <summary>Parses a response body that must be a JSON object; anything else is a <see cref="HranaException"/>.</summary>
    private static JsonElement ParseDocument(HranaResponseBody body)
    {
        JsonElement root;
        try
        {
            root = body.Parse();
        }
        catch (JsonException ex)
        {
            throw Malformed("the body is not valid JSON.", ex);
        }

        return root.ValueKind == JsonValueKind.Object ? root : throw Malformed("the body is not a JSON object.");
    }

    /// <summary>
    /// Returns the <c>results</c> array of a pipeline response after checking that it holds exactly one entry
    /// per request that was sent: a truncated response must not shift the outcomes of a batch.
    /// </summary>
    private static JsonElement GetResults(JsonElement root, int expectedCount, AddedRequests added)
    {
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            throw new HranaException("Hrana response contains no results.");
        }

        // A pipeline outside a transaction ends with a "close" request, and one inside a transaction with a
        // "get_autocommit": the result comes after the ones of the statements and is not one of them.
        var count = results.GetArrayLength();
        expectedCount += added.Skip + (added.AutocommitCheck ? 1 : 0);
        var hasClose = count == expectedCount + 1 && IsResponseOfType(results[count - 1], "close");
        if (count != expectedCount && !hasClose)
        {
            throw Malformed($"expected {expectedCount} result(s) but received {count}.");
        }

        return results;
    }

    private static bool IsResponseOfType(JsonElement entry, string expectedType)
        => entry.ValueKind == JsonValueKind.Object
            && entry.TryGetProperty("response", out var response) && response.ValueKind == JsonValueKind.Object
            && response.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
            && type.ValueEquals(expectedType);

    private static HranaExecuteResult ParseExecuteResult(PipelineResponse response)
    {
        using var _ = response;
        var results = GetResults(response.Root, expectedCount: 1, response.Added);

        var outcome = ParseResultEntry(results[response.Added.Skip]);
        if (outcome.IsError)
        {
            throw StatementError($"Hrana error: {outcome.ErrorMessage}", outcome.HranaCode, response);
        }

        ThrowIfTransactionLost(response);
        return outcome.Result;
    }

    // The answer to a sequence says only whether it worked: it throws, or returns true.
    private static bool CheckSequenceResult(PipelineResponse response)
    {
        using var _ = response;
        var result = GetResults(response.Root, expectedCount: 1, response.Added)[response.Added.Skip];
        if (!IsResponseOfType(result, "sequence"))
        {
            var outcome = ParseResultEntry(result);
            throw outcome.IsError && result.TryGetProperty("error"u8, out JsonElement _)
                ? StatementError($"Hrana error: {outcome.ErrorMessage}", outcome.HranaCode, response)
                : Malformed("the response is not a sequence result.");
        }

        ThrowIfTransactionLost(response);
        return true;
    }

    // The columns of a description have the same shape as the ones of a result.
    private static HranaExecuteResult ParseDescribeResult(PipelineResponse response)
    {
        using var _ = response;
        var entry = GetResults(response.Root, expectedCount: 1, response.Added)[response.Added.Skip];
        if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("error"u8, out JsonElement _))
        {
            var outcome = ParseResultEntry(entry);
            throw StatementError($"Hrana error: {outcome.ErrorMessage}", outcome.HranaCode, response);
        }

        if (!IsResponseOfType(entry, "describe")
            || !entry.GetProperty("response"u8).TryGetProperty("result"u8, out var result) || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("cols"u8, out JsonElement _))
        {
            throw Malformed("the response is not a description.");
        }

        ThrowIfTransactionLost(response);
        return ParseStatementResult(result);
    }

    private static List<HranaStatementOutcome> ParseBatchResult(PipelineResponse response, int expectedCount)
    {
        using var _ = response;
        var results = GetResults(response.Root, expectedCount, response.Added);

        var outcomes = new List<HranaStatementOutcome>(expectedCount);
        for (var i = 0; i < expectedCount; i++)
        {
            outcomes.Add(ParseResultEntry(results[response.Added.Skip + i]));
        }

        if (!outcomes.Exists(o => o.IsError))
        {
            ThrowIfTransactionLost(response);
        }

        return outcomes;
    }

    /// <summary>Parses one entry of the top-level <c>results</c> array (one per pipeline request).</summary>
    private static HranaStatementOutcome ParseResultEntry(JsonElement first)
    {
        if (first.ValueKind != JsonValueKind.Object)
        {
            throw Malformed("a result entry is not a JSON object.");
        }

        var type = first.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;

        if (type == "error")
        {
            var (message, code) = first.TryGetProperty("error", out var error)
                ? ReadError(error)
                : ("unknown pipeline error", null);

            return HranaStatementOutcome.Failure(message, code);
        }

        // Verified wire shape: results[i] = { "type": "ok", "response": { "type": "execute", "result": {...} } }
        if (type != "ok"
            || !first.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
        {
            return HranaStatementOutcome.Failure("Hrana response is not an execute result.");
        }

        return HranaStatementOutcome.Success(ParseStatementResult(result));
    }

    /// <summary>The message and the <c>error.code</c> (e.g. SQLITE_CONSTRAINT) of a Hrana error object.</summary>
    internal static (string Message, string? Code) ReadError(JsonElement error)
    {
        var message = "unknown pipeline error";
        string? code = null;
        if (error.ValueKind == JsonValueKind.Object)
        {
            if (error.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
            {
                message = msg.GetString() ?? message;
            }

            // Keep error.code: it tells a constraint violation from a syntax error.
            if (error.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String)
            {
                code = codeElement.GetString();
            }
        }

        return (message, code);
    }

    /// <summary>Parses the <c>result</c> object of one executed statement (columns, rows, counts).</summary>
    internal static HranaExecuteResult ParseStatementResult(JsonElement result)
    {
        var columns = new List<string>();
        var declaredTypes = new List<string?>();
        if (result.TryGetProperty("cols", out var cols))
        {
            foreach (var col in RequireArray(cols, "cols").EnumerateArray())
            {
                columns.Add(col.ValueKind == JsonValueKind.Object
                    && col.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                        ? name.GetString() ?? string.Empty
                        : string.Empty);
                declaredTypes.Add(col.ValueKind == JsonValueKind.Object
                    && col.TryGetProperty("decltype", out var decltype) && decltype.ValueKind == JsonValueKind.String
                        ? decltype.GetString()
                        : null);
            }
        }

        IReadOnlyList<object?>[] rows = [];
        if (result.TryGetProperty("rows", out var rowArray))
        {
            rows = new IReadOnlyList<object?>[RequireArray(rowArray, "rows").GetArrayLength()];
            var rowIndex = 0;
            foreach (var row in rowArray.EnumerateArray())
            {
                rows[rowIndex++] = DecodeRow(row);
            }
        }

        long affectedRowCount = 0;
        if (result.TryGetProperty("affected_row_count", out var arc) && arc.ValueKind != JsonValueKind.Null)
        {
            if (arc.ValueKind != JsonValueKind.Number || !arc.TryGetInt64(out affectedRowCount))
            {
                throw Malformed("affected_row_count is not an integer.");
            }
        }

        long? lastInsertRowid = null;
        if (result.TryGetProperty("last_insert_rowid", out var lir) && lir.ValueKind != JsonValueKind.Null)
        {
            if (lir.ValueKind != JsonValueKind.String
                || !long.TryParse(lir.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rowid))
            {
                throw Malformed("last_insert_rowid is not an integer.");
            }

            lastInsertRowid = rowid;
        }

        return new HranaExecuteResult(columns, declaredTypes, rows, affectedRowCount, lastInsertRowid);
    }

    /// <summary>
    /// Parses the response of a <c>batch</c> request: <c>step_results</c> and <c>step_errors</c> hold one entry per
    /// step. A step that ran has a result, a failed one has an error, and the steps after a failure have neither
    /// (the server skipped them). The first error is thrown; a step without result and without a prior error is a
    /// malformed response.
    /// </summary>
    private static List<HranaExecuteResult> ParseChainResult(PipelineResponse pipeline, int stepCount)
    {
        using var _ = pipeline;
        var (stepResults, stepErrors) = GetSteps(pipeline, stepCount);

        var results = new List<HranaExecuteResult>(stepCount);
        for (var i = 0; i < stepCount; i++)
        {
            var error = stepErrors[i];
            if (error.ValueKind != JsonValueKind.Null)
            {
                var (message, code) = ReadError(error);
                throw StatementError($"Hrana error in statement {i}: {message}", code, pipeline, (i, stepCount));
            }

            results.Add(ParseStep(stepResults[i], i));
        }

        ThrowIfTransactionLost(pipeline);
        return results;
    }

    private static HranaExecuteResult ParseStep(JsonElement result, int statement)
        => result.ValueKind == JsonValueKind.Object
            ? ParseStatementResult(result)
            : throw Malformed($"statement {statement} has neither a result nor an error.");

    // The steps are the ones HranaRequestWriter.WriteAtomicSteps writes. Null when a row check failed.
    private static List<HranaExecuteResult>? ParseAtomicResult(PipelineResponse pipeline, IReadOnlyList<bool> rowChecks)
    {
        using var _ = pipeline;
        var commit = 1 + rowChecks.Count + rowChecks.Count(c => c);
        var (stepResults, stepErrors) = GetSteps(pipeline, commit + 2);

        ThrowIfFailed(0, "BEGIN", null);
        var results = new List<HranaExecuteResult>(rowChecks.Count);
        var step = 1;
        for (var i = 0; i < rowChecks.Count; i++)
        {
            ThrowIfFailed(step, $"statement {i}", (i, rowChecks.Count));
            results.Add(ParseStep(stepResults[step++], i));
            if (rowChecks[i] && stepErrors[step++].ValueKind != JsonValueKind.Null)
            {
                return stepResults[commit].ValueKind == JsonValueKind.Null
                    ? null
                    : throw Malformed("the transaction was committed although a statement failed.");
            }
        }

        ThrowIfFailed(commit, "COMMIT", null);

        // Without an explicit answer the rows must not pass for saved.
        return stepResults[commit].ValueKind == JsonValueKind.Object
            ? results
            : throw Malformed("the COMMIT has neither a result nor an error.");

        void ThrowIfFailed(int index, string what, (int, int)? failedStatement)
        {
            if (stepErrors[index].ValueKind != JsonValueKind.Null)
            {
                var (message, code) = ReadError(stepErrors[index]);
                throw StatementError($"Hrana error in {what}: {message}", code, pipeline, failedStatement, rolledBack: true);
            }
        }
    }

    // The results and the errors of the steps of a batch, one of each for every step.
    private static (JsonElement Results, JsonElement Errors) GetSteps(PipelineResponse pipeline, int stepCount)
    {
        var entry = GetResults(pipeline.Root, expectedCount: 1, pipeline.Added)[pipeline.Added.Skip];

        if (entry.ValueKind != JsonValueKind.Object)
        {
            throw Malformed("the result entry is not a JSON object.");
        }

        // The whole request can be rejected (an error entry instead of a batch response).
        var entryType = entry.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;
        if (entryType == "error")
        {
            var (rejection, rejectionCode) = entry.TryGetProperty("error", out var rejectionError)
                ? ReadError(rejectionError)
                : ("unknown pipeline error", null);
            throw StatementError($"Hrana error: {rejection}", rejectionCode, pipeline);
        }

        if (entryType != "ok"
            || !entry.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("type", out var responseType) || responseType.ValueKind != JsonValueKind.String
            || responseType.GetString() != "batch"
            || !response.TryGetProperty("result", out var batchResult) || batchResult.ValueKind != JsonValueKind.Object)
        {
            throw Malformed("the response is not a batch result.");
        }

        if (!batchResult.TryGetProperty("step_results", out var stepResults)
            || !batchResult.TryGetProperty("step_errors", out var stepErrors))
        {
            throw Malformed("the batch result has no step_results or step_errors.");
        }

        RequireArray(stepResults, "step_results");
        RequireArray(stepErrors, "step_errors");
        if (stepResults.GetArrayLength() != stepCount || stepErrors.GetArrayLength() != stepCount)
        {
            throw Malformed(
                $"expected {stepCount} step(s) but received {stepResults.GetArrayLength()} result(s) and {stepErrors.GetArrayLength()} error(s).");
        }

        return (stepResults, stepErrors);
    }

    internal static object?[] DecodeRow(JsonElement row)
    {
        var values = new object?[RequireArray(row, "a row").GetArrayLength()];
        var column = 0;
        foreach (var value in row.EnumerateArray())
        {
            values[column++] = DecodeValue(value);
        }

        return values;
    }

    private static JsonElement RequireArray(JsonElement element, string what)
        => element.ValueKind == JsonValueKind.Array ? element : throw Malformed($"{what} is not an array.");

    /// <summary>
    /// Decodes a Hrana value into a CLR object (SQL NULL becomes <see cref="DBNull"/>). A value that does not
    /// have the documented shape is a <see cref="HranaException"/>, never a <see cref="FormatException"/> or a
    /// <see cref="KeyNotFoundException"/>.
    /// </summary>
    internal static object? DecodeValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Malformed("a value is not a JSON object.");
        }

        if (!value.TryGetProperty("type"u8, out var type) || type.ValueKind != JsonValueKind.String)
        {
            throw new HranaException("Unknown Hrana value type: ");
        }

        // The type is compared as UTF-8, without creating a string for every value of the result.
        if (type.ValueEquals("null"u8))
        {
            return DBNull.Value;
        }

        if (type.ValueEquals("integer"u8))
        {
            return value.TryGetProperty("value"u8, out var integer) && TryReadInteger(integer, out var number)
                ? number
                : throw Malformed("an integer value is missing or not an integer.");
        }

        if (type.ValueEquals("text"u8))
        {
            return value.TryGetProperty("value"u8, out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString()
                : throw Malformed("a text value is missing or not a string.");
        }

        if (type.ValueEquals("float"u8))
        {
            return value.TryGetProperty("value"u8, out var real) && real.ValueKind == JsonValueKind.Number
                ? real.GetDouble()
                : throw Malformed("a float value is missing or not a number.");
        }

        if (type.ValueEquals("blob"u8))
        {
            return value.TryGetProperty("base64"u8, out var base64) && base64.ValueKind == JsonValueKind.String
                ? ReadBlob(base64)
                : throw Malformed("a blob value is missing its base64 payload.");
        }

        throw new HranaException($"Unknown Hrana value type: {type.GetString()}");
    }

    // Hrana sends integers as strings (they can exceed 2^53); a plain JSON number is accepted too.
    private static bool TryReadInteger(JsonElement element, out long value)
    {
        value = 0;
        return element.ValueKind switch
        {
            // The digits are read where they are. An escape sequence, which no server uses for a digit, needs the string.
            JsonValueKind.String => long.TryParse(RawText(element), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                || long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            JsonValueKind.Number => element.TryGetInt64(out value),
            _ => false,
        };
    }

    // The bytes of a JSON string between its quotes, with any escape sequence left as it is.
    private static ReadOnlySpan<byte> RawText(JsonElement element) => JsonMarshal.GetRawUtf8Value(element)[1..^1];

    // Turso Cloud returns blobs as UNPADDED base64 (e.g. "AQIDBA" for 4 bytes), while the decoders of .NET require a
    // multiple of 4. The server accepts padded input on the way in, so round-trips stay consistent.
    private static byte[] ReadBlob(JsonElement base64)
    {
        if (TryDecodeBase64(RawText(base64), out var bytes))
        {
            return bytes;
        }

        // Anything unusual (escape sequences, white space, invalid text) is left to the decoder of strings.
        try
        {
            return Convert.FromBase64String(PadBase64(base64.GetString()!));
        }
        catch (FormatException ex)
        {
            throw Malformed("a blob value is not valid base64.", ex);
        }
    }

    // Decodes base64, padded or not, straight into an array of the right size.
    private static bool TryDecodeBase64(ReadOnlySpan<byte> text, out byte[] bytes)
    {
        bytes = [];
        var unpadded = text.TrimEnd((byte)'=');
        var padding = text.Length - unpadded.Length;
        var tail = unpadded[(unpadded.Length - unpadded.Length % 4)..];
        var head = unpadded[..^tail.Length];
        if (tail.Length == 1 || padding > 2 || (padding > 0 && text.Length % 4 != 0))
        {
            return false;
        }

        var result = new byte[head.Length / 4 * 3 + (tail.IsEmpty ? 0 : tail.Length - 1)];
        if (Base64.DecodeFromUtf8(head, result, out _, out var written) != OperationStatus.Done || written != head.Length / 4 * 3)
        {
            return false;
        }

        if (!tail.IsEmpty)
        {
            Span<byte> group = [(byte)'=', (byte)'=', (byte)'=', (byte)'='];
            Span<byte> last = stackalloc byte[3];
            tail.CopyTo(group);
            if (Base64.DecodeFromUtf8(group, last, out _, out var count) != OperationStatus.Done || count != tail.Length - 1)
            {
                return false;
            }

            last[..count].CopyTo(result.AsSpan(written));
        }

        bytes = result;
        return true;
    }

    /// <summary>Adds the '=' padding .NET's base64 decoder requires (no-op when already padded).</summary>
    internal static string PadBase64(string base64)
        => base64.Length % 4 == 0 ? base64 : base64.PadRight(base64.Length + (4 - base64.Length % 4), '=');

    /// <summary>
    /// Clears the current stream baton so the next request opens a fresh Hrana session. Used by
    /// the EF Core retry strategy after a transient network failure: replaying a stale or closed
    /// baton on a retry could otherwise fail instead of recovering.
    /// Waits for a request in flight: its response would otherwise bring back the baton cleared here.
    /// </summary>
    public void ResetStream()
    {
        _streamLock.Wait();
        try
        {
            _baton = null;
        }
        finally
        {
            _streamLock.Release();
        }
    }

    // Tells the server to drop the stream that is still open (a transaction nobody committed, or a stream a failed
    // request left behind), so it does not sit there until it expires. Never throws and never waits long: the
    // server discards an abandoned stream by itself, this only releases it earlier. Skipped when a request is in
    // flight (it holds the lock and its own response decides the stream's fate).
    private void CloseStreamBestEffort()
    {
        var baton = _baton;
        if (baton is null)
        {
            return;
        }

        try
        {
            if (!_streamLock.Wait(0))
            {
                return;
            }

            try
            {
                using var activity = TursoTracing.StartClose();
                using var cts = new CancellationTokenSource(CloseTimeout);
                using var message = CreateCloseMessage(baton);

                // On the thread pool so a synchronization context of the caller cannot deadlock the wait.
                Task.Run(async () =>
                {
                    using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                }).GetAwaiter().GetResult();
            }
            finally
            {
                _streamLock.Release();
            }
        }
        catch (Exception ex) when (IsIgnoredCloseFailure(ex))
        {
            // Best effort: the stream expires on the server anyway.
        }
    }

    // The asynchronous twin of CloseStreamBestEffort (#146): same request, time limit and ignored failures, but the
    // caller's thread is free while the server answers.
    private async Task CloseStreamBestEffortAsync()
    {
        var baton = _baton;
        if (baton is null)
        {
            return;
        }

        try
        {
            // Zero timeout: it never waits, a request in flight only makes it skip the close.
            if (!await _streamLock.WaitAsync(0).ConfigureAwait(false))
            {
                return;
            }

            try
            {
                using var activity = TursoTracing.StartClose();
                using var cts = new CancellationTokenSource(CloseTimeout);
                using var message = CreateCloseMessage(baton);
                using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _streamLock.Release();
            }
        }
        catch (Exception ex) when (IsIgnoredCloseFailure(ex))
        {
            // Best effort: the stream expires on the server anyway.
        }
    }

    /// <summary>
    /// Runs a query whose rows are read while the application asks for them (#145). Only outside a transaction: the
    /// cursor gets a stream of its own.
    /// </summary>
    /// <returns>The cursor, or null when the server cannot run it: the caller uses <see cref="ExecuteStmtAsync"/>.</returns>
    public async Task<HranaCursor?> OpenCursorAsync(
        HranaBatchStatement query, TimeSpan? timeout, CancellationTokenSource execution, CancellationToken cancellationToken)
    {
        var limit = ResolveTimeout(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(execution.Token, cancellationToken);
        linked.CancelAfter(limit);
        using var message = CreateCursorMessage(query);
        var activity = TursoTracing.Start(new HranaRequest([query], HranaRequestKind.Cursor));
        HranaCursor? cursor = null;
        try
        {
            var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            cursor = await StartCursorAsync(response, limit, execution, linked.Token).ConfigureAwait(false);
            return cursor;
        }
        catch (Exception ex)
        {
            var timedOut = ex is OperationCanceledException canceled && IsTimeout(linked, execution, cancellationToken) ? TimedOut(limit, canceled) : null;
            TursoTracing.Fail(activity, timedOut ?? ex);
            if (timedOut is not null)
            {
                throw timedOut;
            }

            throw;
        }
        finally
        {
            HandOver(activity, cursor);
        }
    }

    /// <summary>
    /// The synchronous twin of <see cref="OpenCursorAsync"/>. The request is synchronous; for the body see
    /// <see cref="HranaCursor.Read"/>.
    /// </summary>
    public HranaCursor? OpenCursor(HranaBatchStatement query, TimeSpan? timeout, CancellationTokenSource execution)
    {
        if (!_syncSend)
        {
            return OpenCursorAsync(query, timeout, execution, CancellationToken.None).GetAwaiter().GetResult();
        }

        var limit = ResolveTimeout(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(execution.Token);
        linked.CancelAfter(limit);
        using var message = CreateCursorMessage(query);
        var parent = Activity.Current;
        var activity = TursoTracing.Start(new HranaRequest([query], HranaRequestKind.Cursor));
        HranaCursor? cursor = null;
        try
        {
            var response = _httpClient.Send(message, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            cursor = StartCursorAsync(response, limit, execution, linked.Token).GetAwaiter().GetResult();
            return cursor;
        }
        catch (Exception ex)
        {
            var timedOut = ex is OperationCanceledException canceled && IsTimeout(linked, execution, CancellationToken.None) ? TimedOut(limit, canceled) : null;
            TursoTracing.Fail(activity, timedOut ?? ex);
            if (timedOut is not null)
            {
                throw timedOut;
            }

            throw;
        }
        finally
        {
            HandOver(activity, cursor);
            if (activity is not null)
            {
                Activity.Current = parent; // an asynchronous method does it by itself when it returns
            }
        }
    }

    // The span of a cursor lasts until its reader ends, to show an answer that is cut half way. Without a cursor the
    // query failed, or the ordinary request, which has a span of its own, takes over.
    private static void HandOver(Activity? activity, HranaCursor? cursor)
    {
        if (cursor is null)
        {
            activity?.Stop();
        }
        else if (activity is not null)
        {
            cursor.Trace(activity);
        }
    }

    private static bool IsTimeout(CancellationTokenSource linked, CancellationTokenSource execution, CancellationToken cancellationToken)
        => linked.IsCancellationRequested && !execution.IsCancellationRequested && !cancellationToken.IsCancellationRequested;

    private HttpRequestMessage CreateCursorMessage(HranaBatchStatement query)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Sql);
        ThrowIfBroken();
        return CreateMessage(HranaRequestWriter.WriteCursor(query), CursorUri);
    }

    private async Task<HranaCursor?> StartCursorAsync(
        HttpResponseMessage response, TimeSpan limit, CancellationTokenSource execution, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            using (response)
            {
                // 404: the server has no cursors. 500: sqld answers this way to a text that it cannot parse, without the
                // error code. The pipeline gives the result or the right error, and running a query twice is harmless.
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.InternalServerError)
                {
                    return null;
                }

                using var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
                throw HttpError(response, body);
            }
        }

        var cursor = new HranaCursor(this, response, limit, execution);
        _cursors.TryAdd(cursor, true);
        await cursor.StartAsync(cancellationToken).ConfigureAwait(false); // it disposes itself when it fails
        return cursor;
    }

    /// <summary>
    /// A cursor has ended. Its request cannot carry a <c>close</c>, so its stream is closed with a request of its own.
    /// Nobody waits for it: it would double the time of a small query, and the stream expires anyway.
    /// </summary>
    internal void CursorEnded(HranaCursor cursor, string? baton, Uri? streamUri)
    {
        _cursors.TryRemove(cursor, out _);
        if (baton is not null)
        {
            _ = CloseCursorStreamAsync(baton, streamUri ?? PipelineUri);
        }
    }

    private async Task CloseCursorStreamAsync(string baton, Uri uri)
    {
        try
        {
            using var activity = TursoTracing.StartClose();
            using var cts = new CancellationTokenSource(CloseTimeout);
            using var message = CreateMessage(HranaRequestWriter.WriteClose(baton), uri);
            using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // nobody waits for this task, and a handler of the application can throw anything
        catch (Exception)
#pragma warning restore CA1031
        {
            // Best effort: the stream expires on the server anyway.
        }
    }

    private void EndCursors()
    {
        foreach (var cursor in _cursors.Keys)
        {
            cursor.ConnectionClosed();
        }
    }

    private HttpRequestMessage CreateCloseMessage(string baton)
        => CreateMessage(HranaRequestWriter.WriteClose(baton));

    private static bool IsIgnoredCloseFailure(Exception ex)
        => ex is HttpRequestException or OperationCanceledException or ObjectDisposedException or InvalidOperationException;

    /// <summary>Like <see cref="Dispose"/>, but awaits the <c>close</c> of an open stream instead of blocking the thread.</summary>
    public async ValueTask DisposeAsync()
    {
        // The same flag as Dispose: whichever runs first closes the stream, the other does nothing.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        EndCursors();
        await CloseStreamBestEffortAsync().ConfigureAwait(false);
        _baton = null; // without _streamLock, as in Dispose
    }

    public void Dispose()
    {
        // Only the first caller closes the stream; later calls and a concurrent Dispose do nothing.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        EndCursors();
        CloseStreamBestEffort();

        // Without _streamLock on purpose: a request in flight may hold it, and Dispose must not wait for it. A
        // request made after this is refused (see _disposed).
        _baton = null;

        // Not disposing _streamLock here is deliberate: a PostPipelineAsync call may still be
        // in flight (awaiting the HTTP round trip) holding the semaphore. Disposing it now would
        // make that call's `finally { _streamLock.Release(); }` throw ObjectDisposedException and
        // mask the real result. SemaphoreSlim holds no unmanaged resource unless AvailableWaitHandle
        // is used (it never is here), so leaving it for the GC is safe.
    }
}
