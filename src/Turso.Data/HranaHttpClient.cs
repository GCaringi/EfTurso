using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Turso.Data;

/// <summary>
/// Thrown when the Hrana server reports an error (HTTP status or pipeline error result).
/// </summary>
public sealed class HranaException : Exception
{
    public HranaException(string message) : base(message)
    {
    }
}

/// <summary>
/// Result of a single Hrana "execute" request.
/// </summary>
public sealed record HranaExecuteResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    long AffectedRowCount,
    long? LastInsertRowid);

/// <summary>
/// A named argument for a Hrana statement (SQL uses <c>:name</c>, <c>@name</c> or <c>$name</c> bindings).
/// </summary>
public sealed record NamedArg(string Name, JsonNode? Value);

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
    private readonly HttpClient _httpClient;
    private string? _baton;
    private bool _disposed;

    public HranaHttpClient(string serverUrl, string? token = null)
    {
        // Turso Cloud dashboard URLs use the libsql:// scheme, but the Hrana
        // HTTP endpoint only accepts https:// (or http:// for a local server).
        if (serverUrl.StartsWith("libsql://", StringComparison.OrdinalIgnoreCase))
        {
            serverUrl = "https://" + serverUrl["libsql://".Length..];
        }

        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(serverUrl.TrimEnd('/'))
        };
        if (!string.IsNullOrEmpty(token))
        {
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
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
        var request = new JsonObject
        {
            ["baton"] = _baton,
            ["requests"] = new JsonArray(new JsonObject { ["type"] = "execute", ["stmt"] = stmt })
        };

        var responseJson = await PostPipelineAsync(request, cancellationToken).ConfigureAwait(false);
        return ParseExecuteResult(responseJson);
    }

    private async Task<string> PostPipelineAsync(JsonObject request, CancellationToken cancellationToken)
    {
        using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _httpClient.PostAsync("/v2/pipeline", content, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HranaException($"Hrana HTTP {(int)response.StatusCode}: {ExtractHttpError(body)}");
        }

        // The baton can change on every response while a stream stays open — always capture it.
        using var doc = JsonDocument.Parse(body);
        // The baton can change on every response while a stream stays open, and it becomes
        // null once the stream is closed (e.g. after COMMIT/ROLLBACK) — always capture it,
        // clearing any stale baton so the next request opens a fresh stream.
        if (doc.RootElement.TryGetProperty("baton", out var baton))
        {
            _baton = baton.ValueKind == JsonValueKind.String ? baton.GetString() : null;
        }
        return body;
    }

    private static string ExtractHttpError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                return error.ValueKind == JsonValueKind.String ? error.GetString() ?? body : error.ToString();
            }
        }
        catch (JsonException)
        {
            // fall through
        }
        return body;
    }

    private static HranaExecuteResult ParseExecuteResult(string responseJson)
    {
        using var doc = JsonDocument.Parse(responseJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
        {
            throw new HranaException("Hrana response contains no results.");
        }

        var first = results[0];
        if (first.TryGetProperty("type", out var type) && type.GetString() == "error")
        {
            var message = first.TryGetProperty("error", out var error)
                && error.TryGetProperty("message", out var msg)
                ? msg.GetString()
                : "unknown pipeline error";
            throw new HranaException($"Hrana error: {message}");
        }

        // Verified wire shape: results[0] = { "type": "ok", "response": { "type": "execute", "result": {...} } }
        if (!first.TryGetProperty("response", out var response)
            || !response.TryGetProperty("result", out var result))
        {
            throw new HranaException("Hrana response is not an execute result.");
        }

        var columns = new List<string>();
        if (result.TryGetProperty("cols", out var cols))
        {
            foreach (var col in cols.EnumerateArray())
            {
                columns.Add(col.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty);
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

        return new HranaExecuteResult(columns, rows, affectedRowCount, lastInsertRowid);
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
            "blob" => Convert.FromBase64String(value.GetProperty("base64").GetString()!),
            _ => throw new HranaException($"Unknown Hrana value type: {type}")
        };
    }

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
        _ => new JsonObject { ["type"] = "text", ["value"] = value.ToString() }
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _httpClient.Dispose();
    }
}
