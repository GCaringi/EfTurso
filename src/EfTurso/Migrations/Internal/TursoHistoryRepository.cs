// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Sqlite.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Migrations.Internal;
#else
namespace EfTurso.Migrations.Internal;
#endif

/// <summary>
/// Migrations history repository for Turso/libSQL.
///
/// Subclasses the Sqlite implementation and reuses everything that is compatible with the
/// Hrana wire protocol (one statement per execute): <c>ExistsSql</c>, the
/// <c>__EFMigrationsHistory</c> create/insert/select scripts, etc.
///
/// The only override is the migration database lock: EF Core's
/// <see cref="SqliteHistoryRepository.AcquireDatabaseLock()"/> sends
/// <c>INSERT OR IGNORE ...; SELECT changes();</c> as a single SQL string, which Hrana rejects
/// ("SQL string contains more than one statement"). Here the same lock semantics
/// (a single-row <c>__EFMigrationsLock</c> table claimed via <c>INSERT OR IGNORE</c>) are
/// implemented with one statement per execute, using the affected row count to detect
/// whether the lock was acquired instead of <c>SELECT changes()</c>.
/// </summary>
public class TursoHistoryRepository : SqliteHistoryRepository
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    // The server writes and compares the lock timestamp (strftime('now') in the statements below), so
    // clock skew between migrators cannot make a live lock look stale. Fixed width and UTC, so it
    // compares correctly as text.
    private const string ServerNow = "strftime('%Y-%m-%dT%H:%M:%fZ', 'now'";

    // A lock row older than this is assumed to belong to a migrator that crashed before releasing it.
    // Nothing renews the row while a migration runs: a heartbeat would need a second connection, and
    // its write blocks behind the open migration transaction, so the timeout has to outlast the
    // slowest migration (see TursoDbContextOptionsBuilder.MigrationsLockTimeout).
    private readonly TimeSpan _lockTimeout;

    // The longest this migrator waits for the lock before it gives up (measured on the client).
    private readonly TimeSpan _lockWaitTimeout;

    /// <summary>
    /// Creates the repository. The migration lock timeouts are read from the Turso options of the context
    /// (<c>MigrationsLockTimeout</c> and <c>MigrationsLockWaitTimeout</c>) and default to 5 and 15 minutes.
    /// </summary>
    /// <param name="dependencies">The services the Sqlite history repository needs.</param>
    public TursoHistoryRepository(HistoryRepositoryDependencies dependencies) : base(dependencies)
    {
        var options = dependencies.Options.FindExtension<TursoOptionsExtension>();
        _lockTimeout = options?.MigrationsLockTimeout ?? TursoOptionsExtension.DefaultMigrationsLockTimeout;
        _lockWaitTimeout = options?.MigrationsLockWaitTimeout ?? TursoOptionsExtension.DefaultMigrationsLockWaitTimeout;
    }

    /// <inheritdoc />
    public override IMigrationsDatabaseLock AcquireDatabaseLock()
    {
        var parameters = CreateRelationalCommandParameters();

        // Ensure the lock table exists (single statement).
        Dependencies.RawSqlCommandBuilder
            .Build(CreateLockTableSql())
            .ExecuteNonQuery(parameters);

        // Claim the single lock row; INSERT OR IGNORE reports affected rows, so 1 means
        // we acquired it and 0 means another migrator holds it (retry with backoff), unless
        // it is stale — in which case reclaim it and try again at once. Give up after the wait limit.
        var waited = Stopwatch.StartNew();
        while (ExecuteInsertOrIgnore(parameters) == 0)
        {
            var reclaim = Dependencies.RawSqlCommandBuilder.Build(CreateReclaimStaleLockSql(), [ReclaimAge()]);
            var reclaimed = reclaim.RelationalCommand.ExecuteNonQuery(CreateRelationalCommandParameters(reclaim.ParameterValues));

            if (reclaimed == 0)
            {
                ThrowIfWaitedTooLong(waited);
                Thread.Sleep(RetryDelay);
            }
        }

        return new SqliteMigrationDatabaseLock(
            Dependencies.RawSqlCommandBuilder.Build(CreateDeleteLockSql()),
            parameters,
            this);
    }

    /// <inheritdoc />
    public override async Task<IMigrationsDatabaseLock> AcquireDatabaseLockAsync(CancellationToken cancellationToken = default)
    {
        var parameters = CreateRelationalCommandParameters();

        await Dependencies.RawSqlCommandBuilder
            .Build(CreateLockTableSql())
            .ExecuteNonQueryAsync(parameters, cancellationToken)
            .ConfigureAwait(false);

        var waited = Stopwatch.StartNew();
        while (await ExecuteInsertOrIgnoreAsync(parameters, cancellationToken).ConfigureAwait(false) == 0)
        {
            var reclaim = Dependencies.RawSqlCommandBuilder.Build(CreateReclaimStaleLockSql(), [ReclaimAge()]);
            var reclaimed = await reclaim.RelationalCommand
                .ExecuteNonQueryAsync(CreateRelationalCommandParameters(reclaim.ParameterValues), cancellationToken)
                .ConfigureAwait(false);

            if (reclaimed == 0)
            {
                ThrowIfWaitedTooLong(waited);
                await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        return new SqliteMigrationDatabaseLock(
            Dependencies.RawSqlCommandBuilder.Build(CreateDeleteLockSql()),
            parameters,
            this);
    }

    private int ExecuteInsertOrIgnore(RelationalCommandParameterObject parameters)
        => Dependencies.RawSqlCommandBuilder
            .Build(CreateInsertLockSql())
            .ExecuteNonQuery(parameters);

    private Task<int> ExecuteInsertOrIgnoreAsync(RelationalCommandParameterObject parameters, CancellationToken cancellationToken)
        => Dependencies.RawSqlCommandBuilder
            .Build(CreateInsertLockSql())
            .ExecuteNonQueryAsync(parameters, cancellationToken);

    /// <summary>
    /// Whether the history table is there. Turso Database keeps the names of the tables in lower case, so the comparison of the
    /// Sqlite provider would not find it and every migration would run again.
    /// </summary>
    protected override string ExistsSql
        => "SELECT COUNT(*) FROM \"sqlite_master\" WHERE \"name\" = "
            + Dependencies.TypeMappingSource.GetMapping(typeof(string)).GenerateSqlLiteral(TableName)
            + " COLLATE NOCASE AND \"type\" = 'table';";

    private string LockTable
        => Dependencies.SqlGenerationHelper.DelimitIdentifier(LockTableName);

    private string CreateLockTableSql()
        => $"CREATE TABLE IF NOT EXISTS {LockTable} ("
            + $" {Dependencies.SqlGenerationHelper.DelimitIdentifier("Id")} INTEGER NOT NULL"
            + $" CONSTRAINT {Dependencies.SqlGenerationHelper.DelimitIdentifier("PK_" + LockTableName)} PRIMARY KEY,"
            + $" {Dependencies.SqlGenerationHelper.DelimitIdentifier("Timestamp")} TEXT NOT NULL"
            + ");";

    private string CreateInsertLockSql()
        => $"INSERT OR IGNORE INTO {LockTable}(\"Id\", \"Timestamp\") VALUES(1, {ServerNow}));";

    private string CreateDeleteLockSql()
        => $"DELETE FROM {LockTable};";

    // The cutoff is computed by the server too; the age is a parameter ({0}), so the SQL is constant.
    private string CreateReclaimStaleLockSql()
        => $"DELETE FROM {LockTable} WHERE \"Id\" = 1 AND \"Timestamp\" < {ServerNow}, {{0}});";

    // The strftime modifier: for example "-300 seconds".
    private string ReclaimAge()
        => "-" + _lockTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture) + " seconds";

    private void ThrowIfWaitedTooLong(Stopwatch waited)
    {
        if (_lockWaitTimeout != Timeout.InfiniteTimeSpan && waited.Elapsed >= _lockWaitTimeout)
        {
            throw new TimeoutException(
                $"Could not get the migration lock within {_lockWaitTimeout}: another migrator holds it. "
                + "If no migration is running (a migrator crashed), the lock is taken over once it is older than "
                + $"{_lockTimeout}; to release it now, delete the row of {LockTable} in the database. "
                + "The limits are set with MigrationsLockWaitTimeout and MigrationsLockTimeout.");
        }
    }

    private RelationalCommandParameterObject CreateRelationalCommandParameters(
        IReadOnlyDictionary<string, object?>? parameterValues = null)
        => new(
            Dependencies.Connection,
            parameterValues,
            null,
            Dependencies.CurrentContext.Context,
            Dependencies.CommandLogger,
            CommandSource.Migrations);
}
