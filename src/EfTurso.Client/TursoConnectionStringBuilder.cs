using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace EfTurso.Client;

/// <summary>
/// Parses and builds connection strings for Turso/libSQL.
/// Expected format: "Server=https://db-org.turso.io;Token=..." for a server, "Data Source=app.db" for a local file.
/// </summary>
/// <remarks>
/// Values can be quoted (<c>Token="a;b"</c>) like in any ADO.NET connection string. Keys are case
/// insensitive; <c>AuthToken</c> is a synonym of <c>Token</c>, and <c>Data Source</c> of <c>Server</c> when its value is the
/// address of a server. A connection string has only one of the two.
/// Unknown keys throw <see cref="ArgumentException"/>, so a typo fails at once instead of running
/// without authentication. <see cref="ToString"/> masks the token because builders end up in logs;
/// use <see cref="DbConnectionStringBuilder.ConnectionString"/> to get the real connection string.
/// </remarks>
public sealed class TursoConnectionStringBuilder : DbConnectionStringBuilder
{
    internal const string ServerKey = "Server";
    internal const string DataSourceKey = "Data Source";
    internal const string TokenKey = "Token";
    internal const string DatabaseKey = "Database";
    internal const string MaxResponseSizeKey = "MaxResponseSize";
    internal const string ConnectionLifetimeKey = "ConnectionLifetime";
    internal const string ConnectTimeoutKey = "ConnectTimeout";
    internal const string StreamingKey = "Streaming";

    private const string MaskedToken = "********";

    public TursoConnectionStringBuilder()
    {
    }

    public TursoConnectionStringBuilder(string? connectionString)
    {
        if (!string.IsNullOrEmpty(connectionString))
        {
            ConnectionString = connectionString;
        }
    }

    /// <summary>
    /// The Turso/libSQL server URL (e.g. "https://db-org.turso.io"). Setting it removes <see cref="DataSource"/>.
    /// </summary>
    public string? Server
    {
        get => GetValue(ServerKey);
        set
        {
            base.Remove(DataSourceKey);
            SetValue(ServerKey, value);
        }
    }

    /// <summary>
    /// The path of a local file, or <c>:memory:</c>; <see langword="null"/> for a server. Setting it removes
    /// <see cref="Server"/>. The address of a server is accepted too, and becomes the value of <see cref="Server"/>.
    /// </summary>
    public string? DataSource
    {
        get => GetValue(DataSourceKey);
        set
        {
            base.Remove(ServerKey);
            base.Remove(DataSourceKey);
            SetValue(IsAddress(value) ? ServerKey : DataSourceKey, value);
        }
    }

    // An address without its scheme is not a path either: a mistake has to fail instead of creating a file.
    private static bool IsAddress(string? value)
        => value is not null
            && (value.Contains("://", StringComparison.Ordinal)
                || value.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                || value.TrimEnd('/').EndsWith(".turso.io", StringComparison.OrdinalIgnoreCase)
                || HasPort(value));

    // localhost:8080, but not C:\data.db
    private static bool HasPort(string value)
        => value.LastIndexOf(':') is > 0 and var colon
            && value.AsSpan(colon + 1).TrimEnd('/') is { Length: > 0 } port
            && !port.ContainsAnyExceptInRange('0', '9');

    /// <summary>
    /// Authentication token for Turso Cloud.
    /// </summary>
    public string? Token
    {
        get => GetValue(TokenKey);
        set => SetValue(TokenKey, value);
    }

    /// <summary>
    /// Database name (used for routing in Turso Cloud).
    /// </summary>
    public string? Database
    {
        get => GetValue(DatabaseKey);
        set => SetValue(DatabaseKey, value);
    }

    /// <summary>
    /// The largest response body the client reads, in bytes (default 64 MiB). A bigger response fails with a
    /// <see cref="HranaException"/> instead of being buffered, so a faulty server cannot exhaust memory. Raise it if a
    /// query legitimately returns more.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not a positive whole number.</exception>
    public int? MaxResponseSize
    {
        get => GetInt(MaxResponseSizeKey, allowZero: false);
        set => SetValue(MaxResponseSizeKey, value?.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// How many seconds a pooled HTTP connection is reused before it is closed and the host name is resolved again
    /// (default 120), so DNS changes such as a failover are picked up. <c>0</c> keeps connections for ever.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not a whole number of seconds, zero or more.</exception>
    public int? ConnectionLifetime
    {
        get => GetInt(ConnectionLifetimeKey, allowZero: true);
        set => SetValue(ConnectionLifetimeKey, value?.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// How many seconds opening a connection to the server (DNS, TCP and TLS) may take before the attempt fails with
    /// a timeout failure (<see cref="System.Net.Http.HttpRequestException"/> or <see cref="TimeoutException"/> inside), which the retrying execution strategy treats as
    /// transient. <c>0</c> or not set means no limit of its own: the command timeout still ends a stuck attempt.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not a whole number of seconds, zero or more.</exception>
    public int? ConnectTimeout
    {
        get => GetInt(ConnectTimeoutKey, allowZero: true);
        set => SetValue(ConnectTimeoutKey, value?.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Whether the rows of a query are read from the server while the application reads them, instead of all before the
    /// first one (default <see langword="false"/>). For large results: the memory used does not grow with them, and
    /// <see cref="MaxResponseSize"/> limits a single row. The rows must be read without long pauses, because Turso Cloud
    /// interrupts a result nobody reads for about 10 seconds. It has no effect inside a transaction.
    /// </summary>
    /// <exception cref="ArgumentException">The value is neither <c>true</c> nor <c>false</c>.</exception>
    public bool Streaming
    {
        get => GetValue(StreamingKey) is { } text
            && (bool.TryParse(text, out var value)
                ? value
                : throw new ArgumentException($"'{StreamingKey}' must be true or false, not '{text}'.", StreamingKey));
        set => SetValue(StreamingKey, value ? "true" : null);
    }

    /// <inheritdoc />
    [AllowNull]
    public override object this[string keyword]
    {
        get => base[Stored(keyword)];
        set
        {
            var key = Canonical(keyword);
            if (key == DataSourceKey && IsAddress(Convert.ToString(value, CultureInfo.InvariantCulture)))
            {
                key = ServerKey;
            }

            if ((key == ServerKey && base.ContainsKey(DataSourceKey)) || (key == DataSourceKey && base.ContainsKey(ServerKey)))
            {
                throw new ArgumentException(
                    "The connection string has both a server and a local file: keep 'Server' or 'Data Source', not both.", nameof(keyword));
            }

            base[key] = value;
        }
    }

    /// <inheritdoc />
    public override bool ContainsKey(string keyword) => base.ContainsKey(Stored(keyword));

    /// <inheritdoc />
    public override bool Remove(string keyword) => base.Remove(Stored(keyword));

    /// <inheritdoc />
    public override bool TryGetValue(string keyword, [NotNullWhen(true)] out object? value)
        => base.TryGetValue(Stored(keyword), out value);

    /// <summary>
    /// The connection string with the token masked, safe to log. For the real connection string
    /// use <see cref="DbConnectionStringBuilder.ConnectionString"/>.
    /// </summary>
    public override string ToString()
    {
        if (!base.ContainsKey(TokenKey))
        {
            return ConnectionString;
        }

        var masked = new DbConnectionStringBuilder();
        foreach (string key in Keys)
        {
            masked[key] = string.Equals(key, TokenKey, StringComparison.OrdinalIgnoreCase) ? MaskedToken : base[key];
        }

        return masked.ConnectionString;
    }

    private int? GetInt(string key, bool allowZero)
    {
        var text = GetValue(key);
        if (text is null)
        {
            return null;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && (value > 0 || (allowZero && value == 0))
            ? value
            : throw new ArgumentException(
                $"'{key}' must be a whole number {(allowZero ? "of zero or more" : "greater than zero")}, not '{text}'.",
                key);
    }

    private string? GetValue(string key)
        => base.TryGetValue(key, out var v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    private void SetValue(string key, string? value)
    {
        if (value is null)
        {
            base.Remove(key);
        }
        else
        {
            base[key] = value;
        }
    }

    // The key a value is stored with: the address of a server given as Data Source is under Server.
    private string Stored(string keyword)
        => Canonical(keyword) is var key && key == DataSourceKey && !base.ContainsKey(DataSourceKey) ? ServerKey : key;

    private static string Canonical(string keyword)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        var key = keyword.Trim();
        if (key.Equals(ServerKey, StringComparison.OrdinalIgnoreCase))
        {
            return ServerKey;
        }

        if (key.Equals(DataSourceKey, StringComparison.OrdinalIgnoreCase))
        {
            return DataSourceKey;
        }

        if (key.Equals(TokenKey, StringComparison.OrdinalIgnoreCase) || key.Equals("AuthToken", StringComparison.OrdinalIgnoreCase))
        {
            return TokenKey;
        }

        if (key.Equals(DatabaseKey, StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseKey;
        }

        if (key.Equals(MaxResponseSizeKey, StringComparison.OrdinalIgnoreCase))
        {
            return MaxResponseSizeKey;
        }

        if (key.Equals(ConnectionLifetimeKey, StringComparison.OrdinalIgnoreCase))
        {
            return ConnectionLifetimeKey;
        }

        if (key.Equals(ConnectTimeoutKey, StringComparison.OrdinalIgnoreCase))
        {
            return ConnectTimeoutKey;
        }

        if (key.Equals(StreamingKey, StringComparison.OrdinalIgnoreCase))
        {
            return StreamingKey;
        }

        throw new ArgumentException(
            $"Keyword not supported: '{keyword}'. Supported keywords are Server, Data Source, Token (AuthToken), Database, MaxResponseSize, ConnectionLifetime, ConnectTimeout and Streaming.",
            nameof(keyword));
    }
}
