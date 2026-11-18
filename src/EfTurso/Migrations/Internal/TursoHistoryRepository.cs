// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using System.Globalization;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Sqlite.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.Migrations.Internal;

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

    // A lock row older than this is assumed to belong to a migrator that crashed before releasing
    // it (the row's Timestamp is set when the lock is claimed, in CreateInsertLockSql) — without
    // this, every future migration would retry forever with no way to detect or break a stale lock
    // short of manually deleting the row.
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(5);

    public TursoHistoryRepository(HistoryRepositoryDependencies dependencies) : base(dependencies)
    {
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
        // it is stale — in which case reclaim it so we don't retry forever.
        while (ExecuteInsertOrIgnore(parameters) == 0)
        {
            Dependencies.RawSqlCommandBuilder
                .Build(CreateReclaimStaleLockSql())
                .ExecuteNonQuery(parameters);

            Thread.Sleep(RetryDelay);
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

        while (await ExecuteInsertOrIgnoreAsync(parameters, cancellationToken).ConfigureAwait(false) == 0)
        {
            await Dependencies.RawSqlCommandBuilder
                .Build(CreateReclaimStaleLockSql())
                .ExecuteNonQueryAsync(parameters, cancellationToken)
                .ConfigureAwait(false);

            await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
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

    private string CreateLockTableSql()
        => $"CREATE TABLE IF NOT EXISTS \"{LockTableName}\" (\r\n"
            + $"    \"Id\" INTEGER NOT NULL CONSTRAINT \"PK_{LockTableName}\" PRIMARY KEY,\r\n"
            + "    \"Timestamp\" TEXT NOT NULL\r\n"
            + ");";

    private string CreateInsertLockSql()
    {
        var timestamp = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        return $"INSERT OR IGNORE INTO \"{LockTableName}\"(\"Id\", \"Timestamp\") VALUES(1, '{timestamp}');";
    }

    private string CreateDeleteLockSql()
        => $"DELETE FROM \"{LockTableName}\";";

    private string CreateReclaimStaleLockSql()
    {
        var cutoff = DateTimeOffset.UtcNow.Subtract(LockTimeout).ToString("O", CultureInfo.InvariantCulture);
        return $"DELETE FROM \"{LockTableName}\" WHERE \"Id\" = 1 AND \"Timestamp\" < '{cutoff}';";
    }

    private RelationalCommandParameterObject CreateRelationalCommandParameters()
        => new(
            Dependencies.Connection,
            null,
            null,
            Dependencies.CurrentContext.Context,
            Dependencies.CommandLogger,
            CommandSource.Migrations);
}
