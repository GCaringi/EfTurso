// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using System.Data;
using System.Data.Common;
#if !TURSO_DATABASE
using EfTurso.Metadata.Internal;
#endif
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
#if TURSO_DATABASE
            ThrowForExpressionIndexes(connection, options, []);
            var model = base.Create(connection, options);
            var internalTables = new HashSet<string>();
#else
            var vectorIndexes = ReadVectorIndexes(connection);
            ThrowForExpressionIndexes(connection, options, [.. vectorIndexes.Where(i => i.Parsed is not null).Select(i => i.Name)]);
            var model = base.Create(
                vectorIndexes.Count == 0 ? connection : new HiddenIndexesConnection(connection, vectorIndexes.Select(i => i.Name)), options);
            AddVectorIndexes(model, vectorIndexes);

            // Each vector index has a table of its own.
            var internalTables = vectorIndexes.Select(i => i.Name + "_shadow").ToHashSet(StringComparer.OrdinalIgnoreCase);
#endif
            model.DatabaseName = GetDatabaseName(connection);
            foreach (var table in model.Tables.Where(t => IsInternal(t.Name) || internalTables.Contains(t.Name)).ToList())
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

#if !TURSO_DATABASE
    private readonly record struct VectorIndex(string Table, string Name, (string Column, VectorIndexOptions Options)? Parsed);

    // Parsed is null for one that the model cannot have, such as one with a filter.
    private static List<VectorIndex> ReadVectorIndexes(DbConnection connection)
    {
        var indexes = new List<VectorIndex>();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT "tbl_name", "name", "sql" FROM "sqlite_master"
            WHERE "type" = 'index' AND "sql" LIKE '%libsql\_vector\_idx%' ESCAPE '\'
            ORDER BY "name"
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            indexes.Add(new VectorIndex(reader.GetString(0), reader.GetString(1), CreateTableParser.ParseVectorIndex(reader.GetString(2))));
        }

        return indexes;
    }

    private static void AddVectorIndexes(DatabaseModel model, List<VectorIndex> indexes)
    {
        foreach (var (tableName, name, parsed) in indexes)
        {
            if (parsed is not var (columnName, options)
                || model.Tables.FirstOrDefault(t => t.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase)) is not { } table
                || table.Columns.FirstOrDefault(c => c.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase)) is not { } column)
            {
                continue;
            }

            var index = new DatabaseIndex { Table = table, Name = name };
            index.Columns.Add(column);
            options.WriteTo(index);
            table.Indexes.Add(index);
        }
    }

#endif
    // EF Core has no model for an index on an expression. The base class does not expect it and fails on the missing column
    // name, with an error that says neither which index nor what to do.
    private static void ThrowForExpressionIndexes(DbConnection connection, DatabaseModelFactoryOptions options, HashSet<string> known)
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
            if (!known.Contains(index) && (selected.Count == 0 || selected.Contains(table)))
            {
                throw new NotSupportedException(
                    $"The index '{index}' of the table '{table}' is on an expression, or is a vector index with a filter or an option that "
                    + "IsVectorIndex does not have: EF Core cannot scaffold it. Name the other tables with --table, or scaffold a copy of the database without the index.");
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
