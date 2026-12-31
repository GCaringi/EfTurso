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
/// insensitive, and so are the spaces inside them; <c>AuthToken</c> is a synonym of <c>Token</c>, and <c>Data Source</c> of <c>Server</c> when its value is the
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
    internal const string ModeKey = "Mode";
    internal const string DefaultTimeoutKey = "Default Timeout";
    internal const string ForeignKeysKey = "Foreign Keys";
    internal const string GuidFormatKey = "Guid Format";
    internal const string DateTimeFormatKey = "DateTime Format";
    internal const string DateTimeKindKey = "DateTime Kind";

    private const string MemoryPath = ":memory:";

    private static readonly string[] AllKeys =
    [
        ServerKey, DataSourceKey, TokenKey, DatabaseKey, MaxResponseSizeKey, ConnectionLifetimeKey, ConnectTimeoutKey, StreamingKey,
        ModeKey, DefaultTimeoutKey, ForeignKeysKey, GuidFormatKey, DateTimeFormatKey, DateTimeKindKey,
    ];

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
        get => GetBool(StreamingKey, whenMissing: false);
        set => SetValue(StreamingKey, value ? "true" : null);
    }

    /// <summary>
    /// How a local file is opened (default <see cref="TursoOpenMode.ReadWriteCreate"/>). It is refused with a server, where a
    /// read-only token does the same.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not one of <see cref="TursoOpenMode"/>.</exception>
    public TursoOpenMode Mode
    {
        get => GetEnum<TursoOpenMode>(ModeKey);
        set => SetEnum(ModeKey, value);
    }

    /// <summary>
    /// The timeout, in seconds, of the commands and batches that do not set their own (default
    /// <see cref="TursoCommand.DefaultCommandTimeout"/>). <c>0</c> means no limit.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not a whole number of seconds, zero or more.</exception>
    public int? DefaultTimeout
    {
        get => GetInt(DefaultTimeoutKey, allowZero: true);
        set => SetValue(DefaultTimeoutKey, value?.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Whether the foreign keys are enforced (default <see langword="true"/>). A value that is written is also sent to a
    /// server; without one the client turns them on only where the engine leaves them off.
    /// </summary>
    /// <exception cref="ArgumentException">The value is neither <c>true</c> nor <c>false</c>.</exception>
    public bool ForeignKeys
    {
        get => GetBool(ForeignKeysKey, whenMissing: true);
        set => SetValue(ForeignKeysKey, value ? "true" : "false");
    }

    /// <summary><see cref="ForeignKeys"/>, or <see langword="null"/> when the connection string does not say it.</summary>
    internal bool? WrittenForeignKeys => GetValue(ForeignKeysKey) is null ? null : ForeignKeys;

    /// <summary>
    /// How a <see cref="Guid"/> is stored (default <see cref="TursoGuidFormat.Text"/>). For ADO.NET only: EF Core refuses
    /// another format, because its SQL would not match the values.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not one of <see cref="TursoGuidFormat"/>.</exception>
    public TursoGuidFormat GuidFormat
    {
        get => GetEnum<TursoGuidFormat>(GuidFormatKey);
        set => SetEnum(GuidFormatKey, value);
    }

    /// <summary>
    /// How a <see cref="DateTime"/> and a <see cref="DateTimeOffset"/> are stored (default
    /// <see cref="TursoDateTimeFormat.Text"/>). For ADO.NET only, like <see cref="GuidFormat"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not one of <see cref="TursoDateTimeFormat"/>.</exception>
    public TursoDateTimeFormat DateTimeFormat
    {
        get => GetEnum<TursoDateTimeFormat>(DateTimeFormatKey);
        set => SetEnum(DateTimeFormatKey, value);
    }

    /// <summary>
    /// The kind of the dates in the database. With <see cref="System.DateTimeKind.Utc"/> or
    /// <see cref="System.DateTimeKind.Local"/> a <see cref="DateTime"/> of the other kind is converted when it is written, and
    /// every one read has this kind. With <see cref="System.DateTimeKind.Unspecified"/>, the default, the kind is not kept.
    /// For ADO.NET only, like <see cref="GuidFormat"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not one of <see cref="System.DateTimeKind"/>.</exception>
    public DateTimeKind DateTimeKind
    {
        get => GetEnum<DateTimeKind>(DateTimeKindKey);
        set => SetEnum(DateTimeKindKey, value);
    }

    /// <summary>The path of a local file or <c>:memory:</c>; <see langword="null"/> for a server.</summary>
    internal string? LocalPath
        => DataSource is { Length: > 0 } path ? path
            : string.IsNullOrEmpty(Server) && Mode == TursoOpenMode.Memory ? MemoryPath
            : null;

    internal TursoFormats GetFormats() => new(GuidFormat, DateTimeFormat, DateTimeKind);

    /// <summary>Refuses the options that do not apply to the database.</summary>
    /// <exception cref="ArgumentException">An option does not apply.</exception>
    internal void Validate()
    {
        var mode = Mode; // also reports a wrong value
        if (LocalPath is not { } path)
        {
            if (!string.IsNullOrEmpty(Server) && base.ContainsKey(ModeKey))
            {
                throw new ArgumentException(
                    $"'{ModeKey}' is for a local file and the connection string has a server. To only read from a server use a read-only token.");
            }

            return;
        }

        if (!string.IsNullOrEmpty(Token))
        {
            throw new ArgumentException(
                "The connection string has a local file and a token. For a server write 'Server' with its whole address, for a local file remove the token.");
        }

        if (mode == TursoOpenMode.Memory && path != MemoryPath)
        {
            throw new ArgumentException(
                $"'{ModeKey}=Memory' does not use a file and the connection string has '{path}'. Remove one of the two.");
        }

        if (mode is TursoOpenMode.ReadOnly or TursoOpenMode.ReadWrite && path == MemoryPath)
        {
            throw new ArgumentException(
                $"'{ModeKey}={mode}' needs a database that exists, and one in memory is always new. Remove '{ModeKey}'.");
        }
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

    private bool GetBool(string key, bool whenMissing)
        => GetValue(key) is not { } text ? whenMissing
            : bool.TryParse(text, out var value) ? value
            : throw new ArgumentException($"'{key}' must be true or false, not '{text}'.", key);

    // Only the names: Enum.Parse takes numbers and lists too.
    private T GetEnum<T>(string key)
        where T : struct, Enum
    {
        if (GetValue(key) is not { } text)
        {
            return default;
        }

        var names = Enum.GetNames<T>();
        return Array.FindIndex(names, n => n.Equals(text, StringComparison.OrdinalIgnoreCase)) is >= 0 and var index
            ? Enum.Parse<T>(names[index])
            : throw new ArgumentException($"'{key}' must be {string.Join(", ", names[..^1])} or {names[^1]}, not '{text}'.", key);
    }

    private void SetEnum<T>(string key, T value)
        where T : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"Not a value of '{key}'.");
        }

        SetValue(key, value.Equals(default(T)) ? null : value.ToString());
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
        var key = WithoutSpaces(keyword);
        if (key.Equals("AuthToken", StringComparison.OrdinalIgnoreCase))
        {
            return TokenKey;
        }

        return Array.Find(AllKeys, k => WithoutSpaces(k).Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException(
                $"Keyword not supported: '{keyword}'. Supported keywords are {string.Join(", ", AllKeys)} and AuthToken.",
                nameof(keyword));
    }

    // Some keys have spaces and some do not, so both ways are accepted for all of them.
    private static string WithoutSpaces(string keyword) => keyword.Replace(" ", string.Empty, StringComparison.Ordinal);
}
