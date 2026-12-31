using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

#if TURSO_DATABASE
namespace EfTurso.Database.Infrastructure;
#else
namespace EfTurso.Infrastructure;
#endif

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
    /// Sends the requests through an <see cref="HttpClient"/> of the application instead of the one the provider
    /// shares per server, for resilience handlers, logging, a proxy or a fake handler in tests.
    /// </summary>
    /// <remarks>
    /// The client is never disposed by the provider, and its handler, base address and <see cref="HttpClient.Timeout"/>
    /// are not changed: keep that timeout longer than your command timeouts. The connection string keys
    /// <c>ConnectionLifetime</c> and <c>ConnectTimeout</c> do not apply (the handler decides); the token,
    /// <c>MaxResponseSize</c>, <c>CommandTimeout</c> and cancellation do. All the contexts using these options share the
    /// one client.
    /// </remarks>
    /// <param name="httpClient">The client.</param>
    public virtual TursoDbContextOptionsBuilder UseHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        return WithOption(e => e.WithHttpClientFactory(() => httpClient));
    }

    /// <summary>
    /// Like <see cref="UseHttpClient(HttpClient)"/>, with a factory called each time a connection is created, for
    /// example <c>() =&gt; httpClientFactory.CreateClient("turso")</c> with <c>IHttpClientFactory</c>.
    /// </summary>
    /// <param name="factory">Returns the client to use; the provider does not dispose it.</param>
    public virtual TursoDbContextOptionsBuilder UseHttpClient(Func<HttpClient> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return WithOption(e => e.WithHttpClientFactory(factory));
    }

    /// <summary>
    /// Computes <see cref="decimal"/> values in queries exactly, as C# does, with up to 28 digits: arithmetic, comparisons,
    /// <c>OrderBy</c>, <c>Sum</c>, <c>Average</c>, <c>Min</c> and <c>Max</c>. Without it they are computed as doubles, with
    /// about 15 significant digits. Only for a local file: a server cannot call the functions in C# that it needs, and opening
    /// the connection throws a <see cref="NotSupportedException"/>.
    /// </summary>
    /// <remarks>
    /// It is off by default because the same query can then give other digits on a file and on a server. A result that is too
    /// large for a <see cref="decimal"/> is an error, as in C#. A query is slower, because the engine calls C# for each row.
    /// </remarks>
    /// <param name="enabled">Whether to compute exactly.</param>
    public virtual TursoDbContextOptionsBuilder UseExactDecimals(bool enabled = true)
        => WithOption(e => e.WithExactDecimals(enabled));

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
    /// Sets the longest a migrator waits to get the migration lock (another migrator holds it) before
    /// giving up with a <see cref="TimeoutException" />. The default is 15 minutes.
    /// </summary>
    /// <remarks>
    /// Set it longer than <see cref="MigrationsLockTimeout" /> plus the time a migration may take if
    /// you want a migrator to outwait a crashed one and the migration of another instance.
    /// <see cref="Timeout.InfiniteTimeSpan" /> waits for ever.
    /// </remarks>
    /// <param name="timeout">A positive time span, or <see cref="Timeout.InfiniteTimeSpan" />.</param>
    public virtual TursoDbContextOptionsBuilder MigrationsLockWaitTimeout(TimeSpan timeout)
        => WithOption(e => e.WithMigrationsLockWaitTimeout(timeout));

    /// <summary>
    /// Enables automatic retries on transient Turso Cloud failures (network errors, HTTP timeouts,
    /// throttling 429, server errors 5xx) — the equivalent of SQL Server's <c>EnableRetryOnFailure</c>.
    /// </summary>
    /// <remarks>
    /// Default values of 6 retry attempts and a 30-second maximum delay are used. A transaction you open yourself
    /// must run inside <c>Database.CreateExecutionStrategy().Execute(...)</c>: EF throws when it is opened outside it.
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

