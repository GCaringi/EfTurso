using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Infrastructure;
#else
namespace EfTurso.Infrastructure;
#endif

/// <summary>
/// Database creator for Turso/libSQL.
///
/// A Turso Cloud database is created through the dashboard or CLI, so <see cref="Create"/> is a no-op and
/// <see cref="Delete"/> is not supported. <see cref="Exists"/> checks that the database answers.
/// <c>EnsureCreated</c> therefore only creates the model's tables (and the migrations history
/// table) when the remote database does not have any tables yet.
///
/// A local database is a file, which is created and deleted here.
/// </summary>
public sealed class TursoDatabaseCreator : RelationalDatabaseCreator
{
    // sqlite_% entries (sqlite_sequence, sqlite_stat1, ...) are system tables that always exist on Turso
    // Cloud, so they must not count as "user tables" or EnsureCreated would skip schema creation. Same
    // filter as the built-in SQLite provider. Turso Database also has __turso_% tables of its own; substr, because "_" is a
    // wildcard for LIKE. libSQL keeps libsql_vector_meta_shadow after the last vector index is gone.
    private const string CountUserTablesSql =
        "SELECT COUNT(*) FROM \"sqlite_master\" WHERE \"type\" = 'table' AND \"rootpage\" IS NOT NULL AND \"name\" NOT LIKE 'sqlite_%' AND substr(\"name\", 1, 8) <> '__turso_' AND substr(\"name\", 1, 7) <> 'libsql_';";

    // The cheapest statement that proves the server is reachable, the token is accepted and the database answers.
    private const string ProbeSql = "SELECT 1;";

    private readonly IRawSqlCommandBuilder _rawSqlCommandBuilder;

    /// <summary>
    /// Creates a new Turso database creator.
    /// </summary>
    public TursoDatabaseCreator(
        RelationalDatabaseCreatorDependencies dependencies,
        IRawSqlCommandBuilder rawSqlCommandBuilder)
        : base(dependencies)
        => _rawSqlCommandBuilder = rawSqlCommandBuilder;

    /// <inheritdoc />
    public override void Create()
    {
        // The remote database already exists; there is nothing to create. Opening a file creates it.
        if (LocalPath is not null)
        {
            Dependencies.Connection.Open();
            Dependencies.Connection.Close();
        }
    }

    /// <inheritdoc />
    public override Task CreateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Create();
        return Task.CompletedTask;
    }

    // The path of a local file or :memory:, null for a server.
    private string? LocalPath => (Dependencies.Connection.DbConnection as TursoConnection)?.LocalPath;

    // Asking a file that is not there would create it.
    private bool FileIsMissing => LocalPath is { } path && path != MemoryPath && !File.Exists(path);

    private const string MemoryPath = ":memory:";

    // The file, and what the engines keep next to it.
    private static readonly string[] FileSuffixes = ["", "-wal", "-shm", "-journal", "-log"];

    /// <summary>
    /// Whether the database answers a trivial query. It is <see langword="false" /> only when the server says the
    /// database is not there (HTTP 404). A wrong token, an unreachable server or a timeout are not "the database does
    /// not exist": they throw, with the real cause, instead of letting <c>EnsureCreated</c> go on and fail later with
    /// a less clear error. <c>Database.CanConnect()</c> catches them and returns <see langword="false" />.
    /// </summary>
    public override bool Exists()
    {
        if (FileIsMissing)
        {
            return false;
        }

        try
        {
            _rawSqlCommandBuilder.Build(ProbeSql).ExecuteScalar(Parameters());
            return true;
        }
        catch (HranaException ex) when (ex.StatusCode == 404)
        {
            return false;
        }
    }

    /// <inheritdoc cref="Exists" />
    public override async Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
    {
        if (FileIsMissing)
        {
            return false;
        }

        try
        {
            await _rawSqlCommandBuilder.Build(ProbeSql).ExecuteScalarAsync(Parameters(), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (HranaException ex) when (ex.StatusCode == 404)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public override bool HasTables()
        => ToCount(_rawSqlCommandBuilder.Build(CountUserTablesSql).ExecuteScalar(Parameters())) != 0;

    /// <inheritdoc />
    public override async Task<bool> HasTablesAsync(CancellationToken cancellationToken = default)
        => ToCount(await _rawSqlCommandBuilder.Build(CountUserTablesSql).ExecuteScalarAsync(Parameters(), cancellationToken).ConfigureAwait(false)) != 0;

    /// <summary>
    /// Deletes a local file, or empties a database in memory. A remote database cannot be deleted.
    /// </summary>
    /// <exception cref="NotSupportedException">The database is remote.</exception>
    /// <exception cref="InvalidOperationException">The connection string only allows to read the file.</exception>
    public override void Delete()
    {
        var path = LocalPath ?? throw NotSupported();

        if (Dependencies.Connection.DbConnection is TursoConnection { IsReadOnly: true })
        {
            throw new InvalidOperationException($"The file '{path}' is not deleted: the connection string has 'Mode=ReadOnly'.");
        }

        // A connection the application opened stays open for it, on the new and empty database.
        var connection = Dependencies.Connection.DbConnection;
        var wasOpen = connection.State == ConnectionState.Open;
        connection.Close();
        if (path != MemoryPath)
        {
            foreach (var suffix in FileSuffixes)
            {
                File.Delete(path + suffix);
            }
        }

        if (wasOpen)
        {
            connection.Open();
        }
    }

    /// <inheritdoc cref="Delete" />
    public override Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Delete();
        return Task.CompletedTask;
    }

    private static NotSupportedException NotSupported()
        => new("A Turso Cloud database cannot be deleted from the provider. Use the Turso Cloud dashboard or CLI to delete it.");

    // COUNT(*) comes back as a long today, but the value is read through Convert so an int (another server, a
    // different reader) or a missing value cannot turn into an InvalidCastException during startup.
    private static long ToCount(object? value)
        => value is null or DBNull ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private RelationalCommandParameterObject Parameters()
        => new(
            connection: Dependencies.Connection,
            parameterValues: null,
            readerColumns: null,
            context: Dependencies.CurrentContext.Context,
            logger: Dependencies.CommandLogger,
            commandSource: CommandSource.Migrations);
}
