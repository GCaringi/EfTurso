using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EfTurso.Data;

/// <summary>
/// Result of a single Hrana "execute" request.
/// </summary>
public sealed record HranaExecuteResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<string?> DeclaredTypes,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    long AffectedRowCount,
    long? LastInsertRowid);

/// <summary>
/// A named argument for a Hrana statement (SQL uses <c>:name</c>, <c>@name</c> or <c>$name</c> bindings).
/// </summary>
public sealed record NamedArg(string Name, JsonNode? Value);

/// <summary>
/// One statement to run as part of a <see cref="HranaHttpClient.ExecuteBatchAsync"/> call.
/// </summary>
public sealed record HranaBatchStatement(
    string Sql,
    IReadOnlyList<JsonNode?>? Args = null,
    IReadOnlyList<NamedArg>? NamedArgs = null,
    bool WantRows = false);

/// <summary>
/// Outcome of one statement within a batch: either <see cref="Result"/> is set, or the statement
/// failed and <see cref="ErrorMessage"/> describes why. Unlike <see cref="HranaHttpClient.ExecuteStmtAsync"/>,
/// a batch never throws for a per-statement SQL error — the whole batch runs to completion (Hrana
/// does not abort the pipeline early) and every statement gets its own outcome to inspect.
/// </summary>
public sealed record HranaStatementOutcome(bool IsError, string? ErrorMessage, HranaExecuteResult? Result);

/// <summary>
/// Minimal HTTP client for the Hrana protocol (v2) over HTTP (<c>POST /v2/pipeline</c>).
///
/// Stream lifecycle: the server returns a <c>baton</c> token that must be echoed back on the next
/// request. The baton changes on every response while the stream stays open (generation counter),
/// so it is captured from each response and reused automatically. A null baton means the stream
/// is closed and the next request opens a new one.
/// </summary>
public sealed class HranaHttpClient : IDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Url, string Token), HttpClient> _sharedHttpClients = new();

    private readonly HttpClient _httpClient;

    // Guards the read-send-write sequence around _baton: without it, two overlapping pipeline
    // calls on the same instance could both read the same baton before either writes the new one,
    // sending a now-stale token twice and getting "stream not found: generation mismatch" back from
    // the server. A DbConnection is not meant to be driven concurrently, but this makes the client
    // safe (and simply sequences requests, at negligible cost) even if something upstream does.
    private readonly SemaphoreSlim _streamLock = new(1, 1);
    private string? _baton;

    // Set when a request fails while a transaction stream is open: the server-side stream (and its
    // transaction) is lost, so further statements must not silently run outside the transaction.
    // Cleared by the ROLLBACK that ends the transaction.
    private bool _broken;
    private bool _disposed;

    private static HttpClient GetOrCreateHttpClient(string serverUrl, string? token)
    {
        var baseUri = ValidateServerUrl(serverUrl);
        var key = (baseUri.AbsoluteUri, token ?? string.Empty);
        return _sharedHttpClients.GetOrAdd(key, k =>
        {
            var client = new HttpClient
            {
                BaseAddress = new Uri(k.Url.TrimEnd('/')),
                Timeout = TimeSpan.FromSeconds(100)
            };
            if (!string.IsNullOrEmpty(k.Token))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", k.Token);
            }
            return client;
        });
    }

    /// <summary>
    /// Normalizes <c>libsql://</c> to <c>https://</c> and rejects anything that could send the bearer
    /// token in clear text: only <c>https</c> is accepted, plus <c>http</c> for loopback hosts (a local
    /// <c>sqld</c>). Malformed URLs and URLs carrying user info are rejected too.
    /// </summary>
    private static Uri ValidateServerUrl(string serverUrl)
    {
        var url = serverUrl ?? string.Empty;
        if (url.StartsWith("libsql://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url["libsql://".Length..];
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException("The server URL is not a valid absolute URL.", nameof(serverUrl));
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException("The server URL must not contain user info.", nameof(serverUrl));
        }
        if (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        {
            return uri;
        }
        throw new ArgumentException(
            $"Unsupported scheme '{uri.Scheme}': use https (http is only allowed for loopback hosts).",
            nameof(serverUrl));
    }

    public HranaHttpClient(string serverUrl, string? token = null)
    {
        _httpClient = GetOrCreateHttpClient(serverUrl, token);
    }

    /// <summary>Test seam: uses a caller-supplied <see cref="HttpClient"/> instead of the shared cache.</summary>
    internal HranaHttpClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>Executes one statement and returns its parsed result (sync-over-async).</summary>
    public HranaExecuteResult ExecuteStmt(
        string sql,
        IReadOnlyList<JsonNode?>? args = null,
        IReadOnlyList<NamedArg>? namedArgs = null,
        bool wantRows = false)
        => ExecuteStmtAsync(sql, args, namedArgs, wantRows).GetAwaiter().GetResult();

    /// <summary>Executes one statement asynchronously and returns its parsed result.</summary>
    public async Task<HranaExecuteResult> ExecuteStmtAsync(
        string sql,
        IReadOnlyList<JsonNode?>? args = null,
        IReadOnlyList<NamedArg>? namedArgs = null,
        bool wantRows = false,
        CancellationToken cancellationToken = default)
    {
        var stmt = new JsonObject
        {
            ["sql"] = sql,
            ["args"] = args is null
                ? new JsonArray()
                : new JsonArray(args.Select(a => a?.DeepClone()).ToArray()),
            ["named_args"] = namedArgs is null
                ? new JsonArray()
                : new JsonArray(namedArgs
                    .Select(n => (JsonNode)new JsonObject
                    {
                        ["name"] = n.Name,
                        ["value"] = n.Value?.DeepClone()
                    })
                    .ToArray()),
            ["want_rows"] = wantRows
        };
        var requests = new JsonArray(new JsonObject { ["type"] = "execute", ["stmt"] = stmt });

        if (IsRollback(sql) && await TryAbsorbRollbackAsync(cancellationToken).ConfigureAwait(false))
        {
            return new HranaExecuteResult([], [], [], 0, null);
        }

        var responseJson = await PostPipelineAsync(requests, cancellationToken).ConfigureAwait(false);
        return ParseExecuteResult(responseJson);
    }

    /// <summary>
    /// Executes several statements as a single <c>/v2/pipeline</c> HTTP call, i.e. on the same
    /// underlying libSQL session. This is the only way to guarantee that session state set by one
    /// statement (<c>PRAGMA foreign_keys = OFF</c>, an open <c>BEGIN</c>, ...) is visible to the
    /// next: on Turso Cloud, reusing the response <c>baton</c> across <em>separate</em> HTTP calls
    /// does not reliably preserve that state (observed: a statement that returns rows can cause the
    /// next call's session to silently start fresh even though a baton was supplied)).
    /// Statements that must share session state belong in
    /// one <see cref="ExecuteBatchAsync"/> call, not in separate <see cref="ExecuteStmtAsync"/> calls.
    ///
    /// Unlike <see cref="ExecuteStmtAsync"/>, a failing statement does not stop the batch or throw —
    /// Hrana keeps executing the remaining requests in the pipeline regardless of earlier errors, so
    /// every statement gets its own <see cref="HranaStatementOutcome"/> to inspect.
    /// </summary>
    public async Task<IReadOnlyList<HranaStatementOutcome>> ExecuteBatchAsync(
        IReadOnlyList<HranaBatchStatement> statements,
        CancellationToken cancellationToken = default)
    {
        if (statements.Count == 0)
        {
            return Array.Empty<HranaStatementOutcome>();
        }

        var requests = new JsonArray();
        foreach (var s in statements)
        {
            var stmt = new JsonObject
            {
                ["sql"] = s.Sql,
                ["args"] = s.Args is null
                    ? new JsonArray()
                    : new JsonArray(s.Args.Select(a => a?.DeepClone()).ToArray()),
                ["named_args"] = s.NamedArgs is null
                    ? new JsonArray()
                    : new JsonArray(s.NamedArgs
                        .Select(n => (JsonNode)new JsonObject
                        {
                            ["name"] = n.Name,
                            ["value"] = n.Value?.DeepClone()
                        })
                        .ToArray()),
                ["want_rows"] = s.WantRows
            };
            requests.Add(new JsonObject { ["type"] = "execute", ["stmt"] = stmt });
        }

        var responseJson = await PostPipelineAsync(requests, cancellationToken).ConfigureAwait(false);
        return ParseBatchResult(responseJson, statements.Count);
    }

    /// <summary>
    /// Sends one <c>/v2/pipeline</c> call. Reading <see cref="_baton"/> into the outgoing request,
    /// awaiting the HTTP round trip, and writing back the response's baton all happen while holding
    /// <see cref="_streamLock"/>, so two calls on the same instance can never interleave and race on
    /// the stream token (see the field's comment).
    /// </summary>
    private async Task<string> PostPipelineAsync(JsonArray requests, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _streamLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var request = new JsonObject
            {
                ["baton"] = _baton,
                ["requests"] = requests
            };

            if (_broken)
            {
                throw new InvalidOperationException(
                    "The transaction stream was lost after a failed request; roll back or close the connection before running more statements.");
            }

            string body;
            try
            {
                using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
                using var response = await _httpClient.PostAsync("/v2/pipeline", content, cancellationToken).ConfigureAwait(false);
                body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    throw new HranaException($"Hrana HTTP {(int)response.StatusCode}: {ExtractHttpError(body)}", (int)response.StatusCode, body);
                }

                // The baton can change on every response while a stream stays open, and it becomes
                // null once the stream is closed (e.g. after COMMIT/ROLLBACK) - a response without
                // one counts as null too, so the next request opens a fresh stream.
                using var doc = JsonDocument.Parse(body);
                _baton = doc.RootElement.TryGetProperty("baton", out var baton) && baton.ValueKind == JsonValueKind.String
                    ? baton.GetString()
                    : null;
            }
            catch
            {
                // The stream's state is unknown. Outside a transaction a fresh stream is harmless;
                // inside one, the transaction is gone and must not be continued silently.
                _broken = _baton is not null;
                _baton = null;
                throw;
            }
            return body;
        }
        finally
        {
            _streamLock.Release();
        }
    }

    private static bool IsRollback(string sql)
        => sql.AsSpan().Trim().Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase);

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

    private static HranaExecuteResult ParseExecuteResult(string responseJson)
    {
        using var doc = JsonDocument.Parse(responseJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
        {
            throw new HranaException("Hrana response contains no results.");
        }

        var outcome = ParseResultEntry(results[0]);
        if (outcome.IsError)
        {
            throw new HranaException($"Hrana error: {outcome.ErrorMessage}");
        }

        return outcome.Result!;
    }

    private static List<HranaStatementOutcome> ParseBatchResult(string responseJson, int expectedCount)
    {
        using var doc = JsonDocument.Parse(responseJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("results", out var results))
        {
            throw new HranaException("Hrana response contains no results.");
        }

        var outcomes = new List<HranaStatementOutcome>(expectedCount);
        foreach (var entry in results.EnumerateArray())
        {
            outcomes.Add(ParseResultEntry(entry));
        }
        return outcomes;
    }

    /// <summary>Parses one entry of the top-level <c>results</c> array (one per pipeline request).</summary>
    private static HranaStatementOutcome ParseResultEntry(JsonElement first)
    {
        if (first.TryGetProperty("type", out var type) && type.GetString() == "error")
        {
            var message = first.TryGetProperty("error", out var error)
                && error.TryGetProperty("message", out var msg)
                ? msg.GetString()
                : "unknown pipeline error";
            return new HranaStatementOutcome(true, message, null);
        }

        // Verified wire shape: results[i] = { "type": "ok", "response": { "type": "execute", "result": {...} } }
        if (!first.TryGetProperty("response", out var response)
            || !response.TryGetProperty("result", out var result))
        {
            return new HranaStatementOutcome(true, "Hrana response is not an execute result.", null);
        }

        var columns = new List<string>();
        var declaredTypes = new List<string?>();
        if (result.TryGetProperty("cols", out var cols))
        {
            foreach (var col in cols.EnumerateArray())
            {
                columns.Add(col.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty);
                declaredTypes.Add(col.TryGetProperty("decltype", out var decltype) && decltype.ValueKind == JsonValueKind.String ? decltype.GetString() : null);
            }
        }

        var rows = new List<IReadOnlyList<object?>>();
        if (result.TryGetProperty("rows", out var rowArray))
        {
            foreach (var row in rowArray.EnumerateArray())
            {
                var values = new List<object?>(row.GetArrayLength());
                foreach (var value in row.EnumerateArray())
                {
                    values.Add(DecodeValue(value));
                }
                rows.Add(values);
            }
        }

        var affectedRowCount = result.TryGetProperty("affected_row_count", out var arc) ? arc.GetInt64() : 0;
        long? lastInsertRowid = null;
        if (result.TryGetProperty("last_insert_rowid", out var lir) && lir.ValueKind == JsonValueKind.String)
        {
            lastInsertRowid = long.Parse(lir.GetString()!, CultureInfo.InvariantCulture);
        }

        return new HranaStatementOutcome(false, null, new HranaExecuteResult(columns, declaredTypes, rows, affectedRowCount, lastInsertRowid));
    }

    /// <summary>Decodes a Hrana v2 value into a CLR object (SQL NULL becomes <see cref="DBNull"/>).</summary>
    internal static object? DecodeValue(JsonElement value)
    {
        var type = value.TryGetProperty("type", out var t) ? t.GetString() : null;
        return type switch
        {
            "null" => DBNull.Value,
            "integer" => long.Parse(value.GetProperty("value").GetString()!, CultureInfo.InvariantCulture),
            "float" => value.GetProperty("value").GetDouble(),
            "text" => value.GetProperty("value").GetString(),
            // Turso Cloud returns blobs as UNPADDED base64 (e.g. "AQIDBA" for 4 bytes), while
            // Convert.FromBase64String requires a multiple of 4. Re-pad before decoding; the
            // server accepts padded input on the way in, so round-trips stay consistent.
            "blob" => Convert.FromBase64String(PadBase64(value.GetProperty("base64").GetString()!)),
            _ => throw new HranaException($"Unknown Hrana value type: {type}")
        };
    }

    /// <summary>Adds the '=' padding .NET's base64 decoder requires (no-op when already padded).</summary>
    internal static string PadBase64(string base64)
        => base64.Length % 4 == 0 ? base64 : base64.PadRight(base64.Length + (4 - base64.Length % 4), '=');

    /// <summary>Encodes a CLR object into a Hrana v2 value node.</summary>
    internal static JsonNode? EncodeValue(object? value) => value switch
    {
        null => new JsonObject { ["type"] = "null" },
        DBNull => new JsonObject { ["type"] = "null" },
        bool b => new JsonObject { ["type"] = "integer", ["value"] = b ? "1" : "0" },
        byte[] bytes => new JsonObject { ["type"] = "blob", ["base64"] = Convert.ToBase64String(bytes) },
        string s => new JsonObject { ["type"] = "text", ["value"] = s },
        long l => new JsonObject { ["type"] = "integer", ["value"] = l.ToString(CultureInfo.InvariantCulture) },
        int i => new JsonObject { ["type"] = "integer", ["value"] = i.ToString(CultureInfo.InvariantCulture) },
        short s => new JsonObject { ["type"] = "integer", ["value"] = s.ToString(CultureInfo.InvariantCulture) },
        byte b => new JsonObject { ["type"] = "integer", ["value"] = b.ToString(CultureInfo.InvariantCulture) },
        double d => new JsonObject { ["type"] = "float", ["value"] = d },
        float f => new JsonObject { ["type"] = "float", ["value"] = f },
        decimal m => new JsonObject { ["type"] = "float", ["value"] = (double)m },
        DateTime dt => new JsonObject { ["type"] = "text", ["value"] = dt.ToString("O", CultureInfo.InvariantCulture) },
        DateTimeOffset dto => new JsonObject { ["type"] = "text", ["value"] = dto.ToString("O", CultureInfo.InvariantCulture) },
        IFormattable formattable => new JsonObject { ["type"] = "text", ["value"] = formattable.ToString(null, CultureInfo.InvariantCulture) },
        _ => new JsonObject { ["type"] = "text", ["value"] = value.ToString() }
    };

    /// <summary>
    /// Clears the current stream baton so the next request opens a fresh Hrana session. Used by
    /// the EF Core retry strategy after a transient network failure: replaying a stale or closed
    /// baton on a retry could otherwise fail instead of recovering.
    /// </summary>
    internal void ResetStream() => _baton = null;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _baton = null;

        // Not disposing _streamLock here is deliberate: a PostPipelineAsync call may still be
        // in flight (awaiting the HTTP round trip) holding the semaphore. Disposing it now would
        // make that call's `finally { _streamLock.Release(); }` throw ObjectDisposedException and
        // mask the real result. SemaphoreSlim holds no unmanaged resource unless AvailableWaitHandle
        // is used (it never is here), so leaving it for the GC is safe.
    }
}
