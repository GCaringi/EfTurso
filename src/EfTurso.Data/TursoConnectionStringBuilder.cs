namespace EfTurso.Data;

/// <summary>
/// Parses and builds connection strings for Turso/libSQL.
/// Expected format: "Server=https://db-org.turso.io;Token=..."
/// </summary>
public sealed class TursoConnectionStringBuilder
{
    private readonly Dictionary<string, string> _properties = new(StringComparer.OrdinalIgnoreCase);

    public TursoConnectionStringBuilder()
    {
    }

    public TursoConnectionStringBuilder(string? connectionString)
    {
        if (!string.IsNullOrEmpty(connectionString))
            Parse(connectionString);
    }

    /// <summary>
    /// The Turso/libSQL server URL (e.g. "https://db-org.turso.io").
    /// </summary>
    public string? Server
    {
        get => GetValue("Server");
        set => SetValue("Server", value);
    }

    /// <summary>
    /// Authentication token for Turso Cloud.
    /// </summary>
    public string? Token
    {
        get => GetValue("Token");
        set => SetValue("Token", value);
    }

    /// <summary>
    /// Database name (used for routing in Turso Cloud).
    /// </summary>
    public string? Database
    {
        get => GetValue("Database");
        set => SetValue("Database", value);
    }

    /// <summary>
    /// Returns the full connection string.
    /// </summary>
    public override string ToString()
        => string.Join(";", _properties.Select(kvp => $"{kvp.Key}={kvp.Value}"));

    private string? GetValue(string key)
        => _properties.TryGetValue(key, out var v) ? v : null;

    private void SetValue(string key, string? value)
    {
        if (value is null)
            _properties.Remove(key);
        else
            _properties[key] = value;
    }

    private void Parse(string connectionString)
    {
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eqIndex = part.IndexOf('=');
            if (eqIndex > 0)
            {
                var key = part[..eqIndex].Trim();
                var value = part[(eqIndex + 1)..].Trim();
                _properties[key] = value;
            }
        }
    }
}
