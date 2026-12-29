using System.Data.Common;
using EfTurso.Client;

namespace EfTurso.Data;

/// <summary>
/// Creates connections to a local SQLite file, which needs no server, or to a Turso/libSQL server.
/// </summary>
/// <example>
/// <code>
/// await using var source = new TursoSqliteDataSource("Data Source=app.db");
/// await using var connection = await source.OpenConnectionAsync();
/// </code>
/// </example>
public sealed class TursoSqliteDataSource : DbDataSource
{
    private readonly string _connectionString;

    /// <summary>Creates a data source.</summary>
    /// <param name="connectionString">
    /// <c>Data Source=app.db</c> for a file, which is created if it does not exist; <c>Data Source=:memory:</c> for a
    /// database that lives as long as its connection; <c>Server=https://...;Token=...</c> for a server.
    /// </param>
    public TursoSqliteDataSource(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <summary>The connection string, with the token masked.</summary>
    public override string ConnectionString => new TursoConnectionStringBuilder(_connectionString).ToString();

    /// <summary>Creates a closed connection.</summary>
    public new TursoConnection CreateConnection() => new(_connectionString, SqliteEngine.Instance);

    /// <inheritdoc />
    protected override DbConnection CreateDbConnection() => CreateConnection();
}
