using EfTurso.Client;
using System.Data.Common;

namespace EfTurso.Database.Data;

/// <summary>
/// Creates connections to a Turso Database: a file or memory inside the process, or a remote database.
/// </summary>
/// <example>
/// <code>
/// await using var source = new TursoDatabaseDataSource("Data Source=app.db");
/// await using var connection = await source.OpenConnectionAsync();
/// </code>
/// </example>
public sealed class TursoDatabaseDataSource : DbDataSource
{
    private readonly string _connectionString;

    /// <summary>Creates a data source.</summary>
    /// <param name="connectionString">
    /// <c>Data Source=app.db</c> for a file, which is created if it does not exist; <c>Data Source=:memory:</c> for a
    /// database that lives as long as its connection; <c>Server=https://...;Token=...</c> for a remote one.
    /// </param>
    public TursoDatabaseDataSource(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <summary>The connection string, with the token masked.</summary>
    public override string ConnectionString => new TursoConnectionStringBuilder(_connectionString).ToString();

    /// <summary>The version of the engine inside the process.</summary>
    public static unsafe string EngineVersion
        => System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)TursoDatabaseNativeMethods.turso_version()) ?? string.Empty;

    /// <summary>Creates a closed connection.</summary>
    public new TursoConnection CreateConnection() => new(_connectionString, TursoDatabaseEngine.Instance);

    /// <inheritdoc />
    protected override DbConnection CreateDbConnection() => CreateConnection();
}
