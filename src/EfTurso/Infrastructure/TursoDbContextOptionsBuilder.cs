using EfTurso.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace EfTurso.Infrastructure;

/// <summary>
/// Allows Turso/libSQL specific configuration to be performed on <see cref="DbContextOptionsBuilder"/>.
/// </summary>
public class TursoDbContextOptionsBuilder : RelationalDbContextOptionsBuilder<TursoDbContextOptionsBuilder, TursoOptionsExtension>
{
    /// <summary>
    /// Creates a new builder with the given options builder.
    /// </summary>
    /// <param name="optionsBuilder">The options builder.</param>
    public TursoDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder)
        : base(optionsBuilder)
    {
    }

    /// <summary>
    /// Sets how long the migration lock may go without being renewed before another migrator treats it
    /// as abandoned (the migrator crashed) and takes it over. The default is 5 minutes.
    /// </summary>
    /// <remarks>
    /// The lock is not renewed while a migration runs, so set this longer than your slowest migration
    /// (a backfill or an index on a large table): after that time a second migrator takes the lock and
    /// runs in parallel with the first. The age is measured with the server clock.
    /// </remarks>
    /// <param name="timeout">A positive time span.</param>
    public virtual TursoDbContextOptionsBuilder MigrationsLockTimeout(TimeSpan timeout)
        => WithOption(e => e.WithMigrationsLockTimeout(timeout));

    /// <summary>
    /// Enables automatic retries on transient Turso Cloud failures (network errors, HTTP timeouts,
    /// throttling 429, server errors 5xx) — the equivalent of SQL Server's <c>EnableRetryOnFailure</c>.
    /// </summary>
    /// <remarks>
    /// Default values of 6 retry attempts and a 30-second maximum delay are used. Not supported inside
    /// user-initiated transactions (EF throws when the strategy is combined with an explicit transaction).
    /// </remarks>
    public virtual TursoDbContextOptionsBuilder EnableRetryOnFailure()
        => ExecutionStrategy(c => new TursoRetryingExecutionStrategy(c));

    /// <summary>
    /// Enables automatic retries on transient Turso Cloud failures (network errors, HTTP timeouts,
    /// throttling 429, server errors 5xx) — the equivalent of SQL Server's <c>EnableRetryOnFailure</c>.
    /// </summary>
    /// <param name="maxRetryCount">The maximum number of retry attempts.</param>
    public virtual TursoDbContextOptionsBuilder EnableRetryOnFailure(int maxRetryCount)
        => ExecutionStrategy(c => new TursoRetryingExecutionStrategy(c, maxRetryCount));

    /// <summary>
    /// Enables automatic retries on transient Turso Cloud failures (network errors, HTTP timeouts,
    /// throttling 429, server errors 5xx) — the equivalent of SQL Server's <c>EnableRetryOnFailure</c>.
    /// </summary>
    /// <param name="maxRetryCount">The maximum number of retry attempts.</param>
    /// <param name="maxRetryDelay">The maximum delay between retries.</param>
    public virtual TursoDbContextOptionsBuilder EnableRetryOnFailure(int maxRetryCount, TimeSpan maxRetryDelay)
        => ExecutionStrategy(c => new TursoRetryingExecutionStrategy(c, maxRetryCount, maxRetryDelay));
}

