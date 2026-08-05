using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace Turso.EntityFrameworkCore.Infrastructure;

/// <summary>
/// Database creator for Turso/libSQL.
///
/// A Turso Cloud database always exists (it is created via the dashboard/CLI), so
/// <see cref="Exists"/> is always <see langword="true"/> and <see cref="Create"/> is a no-op.
/// <c>EnsureCreated</c> therefore only creates the model's tables (and the migrations history
/// table) when the remote database does not have any tables yet.
/// </summary>
public class TursoDatabaseCreator : RelationalDatabaseCreator
{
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
        // The remote database already exists; there is nothing to create.
    }

    /// <inheritdoc />
    public override bool Exists()
        => true;

    /// <inheritdoc />
    public override bool HasTables()
    {
        // sqlite_% entries (sqlite_sequence, sqlite_stat1, ...) are system tables that always
        // exist on Turso Cloud, so they must not count as "user tables" or EnsureCreated would
        // skip schema creation. Same filter as the built-in SQLite provider.
        var count = (long)_rawSqlCommandBuilder
            .Build("SELECT COUNT(*) FROM \"sqlite_master\" WHERE \"type\" = 'table' AND \"rootpage\" IS NOT NULL AND \"name\" NOT LIKE 'sqlite_%';")
            .ExecuteScalar(
                new RelationalCommandParameterObject(
                    Dependencies.Connection,
                    null,
                    null,
                    Dependencies.CurrentContext.Context,
                    Dependencies.CommandLogger,
                    CommandSource.Migrations))!;

        return count != 0;
    }

    /// <inheritdoc />
    public override void Delete()
        => throw new NotSupportedException(
            "A Turso Cloud database cannot be deleted from the provider. Use the Turso Cloud dashboard or CLI to delete it.");
}
