// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Scaffolding.Metadata;
using Microsoft.EntityFrameworkCore.Sqlite.Scaffolding.Internal;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Scaffolding.Internal;
#else
namespace EfTurso.Scaffolding.Internal;
#endif

/// <summary>
/// Reads the schema of a Turso database for <c>dotnet ef dbcontext scaffold</c>.
///
/// The queries are the ones of the Sqlite provider, sent through a <see cref="TursoConnection"/>. Added here: what that
/// provider asks the native library for (<see cref="CreateTableParser"/>), and leaving out the tables that are not of
/// the application.
/// </summary>
public class TursoDatabaseModelFactory(
    IDiagnosticsLogger<DbLoggerCategory.Scaffolding> logger,
    IRelationalTypeMappingSource typeMappingSource) : SqliteDatabaseModelFactory(logger, typeMappingSource)
{
    // The lock of the migrations: EF Core 11 leaves it out by itself, EF Core 10 does not.
    private const string MigrationsLockTable = "__EFMigrationsLock";

    // Tables that libSQL creates for its own features (vector indexes, WebAssembly functions).
    private const string LibSqlTablePrefix = "libsql_";

    // Tables of Turso Database.
    private const string TursoTablePrefix = "__turso_";

    /// <inheritdoc />
    public override DatabaseModel Create(string connectionString, DatabaseModelFactoryOptions options)
    {
        using var connection = new TursoConnection(connectionString, ProviderEngine.Instance);
        return Create(connection, options);
    }

    /// <inheritdoc />
    public override DatabaseModel Create(DbConnection connection, DatabaseModelFactoryOptions options)
    {
        if (connection is not TursoConnection)
        {
            return base.Create(connection, options);
        }

        var startedOpen = connection.State == ConnectionState.Open;
        if (!startedOpen)
        {
            connection.Open();
        }

        try
        {
            ThrowForExpressionIndexes(connection, options);
            var model = base.Create(connection, options);
            model.DatabaseName = GetDatabaseName(connection);
            foreach (var table in model.Tables.Where(t => IsInternal(t.Name)).ToList())
            {
                model.Tables.Remove(table);
            }

            CompleteColumns(connection, model);
            return model;
        }
        finally
        {
            if (!startedOpen)
            {
                connection.Close();
            }
        }
    }

    // EF Core has no model for an index on an expression, such as a vector index of libSQL. The base class does not expect
    // it and fails on the missing column name, with an error that says neither which index nor what to do.
    private static void ThrowForExpressionIndexes(DbConnection connection, DatabaseModelFactoryOptions options)
    {
        var selected = options.Tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        // Turso Database puts the expression in the name: only the number says that it is no column.
        command.CommandText =
            """
            SELECT DISTINCT m."tbl_name", m."name"
            FROM "sqlite_master" AS m, pragma_index_xinfo(m."name") AS x
            WHERE m."type" = 'index' AND x."key" = 1 AND (x."name" IS NULL OR x."cid" < 0)
            ORDER BY m."tbl_name", m."name"
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var (table, index) = (reader.GetString(0), reader.GetString(1));
            if (selected.Count == 0 || selected.Contains(table))
            {
                throw new NotSupportedException(
                    $"The index '{index}' of the table '{table}' is on an expression (a vector index is one too), which EF Core "
                    + "cannot scaffold. Name the other tables with --table, or scaffold a copy of the database without the index.");
            }
        }
    }

    private static bool IsInternal(string table)
        => table.Equals(MigrationsLockTable, StringComparison.OrdinalIgnoreCase)
            // The Sqlite provider leaves it out by its exact name, which Turso Database writes in lower case.
            || table.Equals(HistoryRepository.DefaultTableName, StringComparison.OrdinalIgnoreCase)
            || table.StartsWith(LibSqlTablePrefix, StringComparison.OrdinalIgnoreCase)
            || table.StartsWith(TursoTablePrefix, StringComparison.OrdinalIgnoreCase);

    // The name of the context comes from here. A Turso host is "database-organization.turso.io", possibly with the region
    // in the middle: its first label. The host of a local sqld says nothing about the database.
    private static string GetDatabaseName(DbConnection connection)
        => connection is TursoConnection { LocalPath: { } path }
            ? Path.GetFileNameWithoutExtension(path) is { Length: > 0 } name && path != ":memory:" ? name : "Main"
            : GetDatabaseName(connection.DataSource);

    internal static string GetDatabaseName(string host)
        => Uri.CheckHostName(host) == UriHostNameType.Dns && host.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot
            ? host[..dot]
            : "Main";

    private static void CompleteColumns(DbConnection connection, DatabaseModel model)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """SELECT "name", "sql" FROM "sqlite_master" WHERE "type" = 'table' AND "sql" LIKE 'CREATE TABLE%'""";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var name = reader.GetString(0);
            if (model.Tables.FirstOrDefault(t => t is not DatabaseView && t.Name == name) is not { } table)
            {
                continue;
            }

            foreach (var (columnName, facts) in CreateTableParser.Parse(reader.GetString(1)))
            {
                if (table.Columns.FirstOrDefault(c => c.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase)) is not { } column)
                {
                    continue;
                }

                if (facts.AutoIncrement)
                {
                    column.ValueGenerated = ValueGenerated.OnAdd;
                }

                column.StoreType = facts.VectorType ?? column.StoreType;

                // BINARY is the default.
                if (!string.Equals(facts.Collation, "BINARY", StringComparison.OrdinalIgnoreCase))
                {
                    column.Collation = facts.Collation;
                }
            }
        }
    }
}
