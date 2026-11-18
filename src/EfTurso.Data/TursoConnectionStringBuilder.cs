using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace EfTurso.Data;

/// <summary>
/// Parses and builds connection strings for Turso/libSQL.
/// Expected format: "Server=https://db-org.turso.io;Token=..."
/// </summary>
/// <remarks>
/// Values can be quoted (<c>Token="a;b"</c>) like in any ADO.NET connection string. Keys are case
/// insensitive; <c>Data Source</c> is a synonym of <c>Server</c> and <c>AuthToken</c> of <c>Token</c>.
/// Unknown keys throw <see cref="ArgumentException"/>, so a typo fails at once instead of running
/// without authentication. <see cref="ToString"/> masks the token because builders end up in logs;
/// use <see cref="DbConnectionStringBuilder.ConnectionString"/> to get the real connection string.
/// </remarks>
public sealed class TursoConnectionStringBuilder : DbConnectionStringBuilder
{
    internal const string ServerKey = "Server";
    internal const string TokenKey = "Token";
    internal const string DatabaseKey = "Database";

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
    /// The Turso/libSQL server URL (e.g. "https://db-org.turso.io").
    /// </summary>
    public string? Server
    {
        get => GetValue(ServerKey);
        set => SetValue(ServerKey, value);
    }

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

    /// <inheritdoc />
    [AllowNull]
    public override object this[string keyword]
    {
        get => base[Canonical(keyword)];
        set => base[Canonical(keyword)] = value;
    }

    /// <inheritdoc />
    public override bool ContainsKey(string keyword) => base.ContainsKey(Canonical(keyword));

    /// <inheritdoc />
    public override bool Remove(string keyword) => base.Remove(Canonical(keyword));

    /// <inheritdoc />
    public override bool TryGetValue(string keyword, [NotNullWhen(true)] out object? value)
        => base.TryGetValue(Canonical(keyword), out value);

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

    private static string Canonical(string keyword)
    {
        ArgumentNullException.ThrowIfNull(keyword);
        var key = keyword.Trim();
        if (key.Equals(ServerKey, StringComparison.OrdinalIgnoreCase) || key.Equals("Data Source", StringComparison.OrdinalIgnoreCase))
        {
            return ServerKey;
        }

        if (key.Equals(TokenKey, StringComparison.OrdinalIgnoreCase) || key.Equals("AuthToken", StringComparison.OrdinalIgnoreCase))
        {
            return TokenKey;
        }

        if (key.Equals(DatabaseKey, StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseKey;
        }

        throw new ArgumentException(
            $"Keyword not supported: '{keyword}'. Supported keywords are Server (Data Source), Token (AuthToken) and Database.",
            nameof(keyword));
    }
}
