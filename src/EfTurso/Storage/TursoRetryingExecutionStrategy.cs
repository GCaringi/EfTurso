using EfTurso.Client;
using EfTurso.Infrastructure;
using EfTurso.Storage.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.Storage;

/// <summary>
/// An <see cref="IExecutionStrategy"/> implementation for retrying failed executions on transient
/// Turso Cloud failures: network errors, HTTP timeouts, throttling (429), server errors (5xx), transactions
/// the server rolled back because they were idle for too long, and transactions refused because another connection writes.
///
/// Enabled via <c>UseTurso(o =&gt; o.EnableRetryOnFailure())</c> — the equivalent of SQL Server's
/// <c>EnableRetryOnFailure</c> for Turso.
/// </summary>
/// <remarks>
/// The service lifetime is <see cref="ServiceLifetime.Scoped"/>. Each <see cref="DbContext"/>
/// instance uses its own instance of this service. Unless the constructor says otherwise, at most 6 retries are
/// made and the delay between two attempts is at most 30 seconds.
/// <para>
/// When the server answers 429 or 503 with a <c>Retry-After</c> header (<see cref="HranaException.RetryAfter"/>),
/// the strategy waits at least that long before the next attempt, but never longer than the maximum retry delay
/// configured here.
/// </para>
/// </remarks>
public class TursoRetryingExecutionStrategy : ExecutionStrategy
{
    private readonly TimeSpan _maxRetryDelay;

    /// <summary>
    /// Creates a new instance of <see cref="TursoRetryingExecutionStrategy"/> with the default retry count (6) and
    /// maximum delay (30 seconds).
    /// </summary>
    /// <param name="context">The context on which the operations will be invoked.</param>
    public TursoRetryingExecutionStrategy(DbContext context)
        : this(context, DefaultMaxRetryCount)
    {
    }

    /// <inheritdoc cref="TursoRetryingExecutionStrategy(DbContext)"/>
    /// <param name="dependencies">Parameter object containing service dependencies.</param>
    public TursoRetryingExecutionStrategy(ExecutionStrategyDependencies dependencies)
        : this(dependencies, DefaultMaxRetryCount)
    {
    }

    /// <inheritdoc cref="TursoRetryingExecutionStrategy(DbContext, int, TimeSpan)"/>
    /// <param name="context">The context on which the operations will be invoked.</param>
    /// <param name="maxRetryCount">The maximum number of retry attempts.</param>
    public TursoRetryingExecutionStrategy(DbContext context, int maxRetryCount)
        : this(context, maxRetryCount, DefaultMaxDelay)
    {
    }

    /// <inheritdoc cref="TursoRetryingExecutionStrategy(DbContext, int, TimeSpan)"/>
    /// <param name="dependencies">Parameter object containing service dependencies.</param>
    /// <param name="maxRetryCount">The maximum number of retry attempts.</param>
    public TursoRetryingExecutionStrategy(ExecutionStrategyDependencies dependencies, int maxRetryCount)
        : this(dependencies, maxRetryCount, DefaultMaxDelay)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="TursoRetryingExecutionStrategy"/>.
    /// </summary>
    /// <param name="context">The context on which the operations will be invoked.</param>
    /// <param name="maxRetryCount">The maximum number of retry attempts.</param>
    /// <param name="maxRetryDelay">The maximum delay between retries.</param>
    public TursoRetryingExecutionStrategy(DbContext context, int maxRetryCount, TimeSpan maxRetryDelay)
        : base(context, maxRetryCount, maxRetryDelay)
    {
        _maxRetryDelay = maxRetryDelay;
    }

    /// <inheritdoc cref="TursoRetryingExecutionStrategy(DbContext, int, TimeSpan)"/>
    /// <param name="dependencies">Parameter object containing service dependencies.</param>
    /// <param name="maxRetryCount">The maximum number of retry attempts.</param>
    /// <param name="maxRetryDelay">The maximum delay between retries.</param>
    public TursoRetryingExecutionStrategy(ExecutionStrategyDependencies dependencies, int maxRetryCount, TimeSpan maxRetryDelay)
        : base(dependencies, maxRetryCount, maxRetryDelay)
    {
        _maxRetryDelay = maxRetryDelay;
    }

    /// <summary>
    /// Determines whether the specified exception represents a transient failure that can be
    /// compensated by a retry.
    /// </summary>
    /// <param name="exception">The exception object to be verified.</param>
    /// <returns><see langword="true"/> if the exception is transient, otherwise <see langword="false"/>.</returns>
    protected override bool ShouldRetryOn(Exception exception)
        => TursoTransientExceptionDetector.ShouldRetryOn(exception);

    /// <summary>
    /// The delay before the next attempt: the default exponential backoff, or the server's <c>Retry-After</c> when
    /// that is longer (never more than the maximum retry delay).
    /// </summary>
    protected override TimeSpan? GetNextDelay(Exception lastException)
    {
        var delay = base.GetNextDelay(lastException);
        if (delay is null)
        {
            return null;
        }

        for (var e = lastException; e is not null; e = e.InnerException)
        {
            if (e is HranaException { RetryAfter: { } retryAfter } && retryAfter > delay)
            {
                return retryAfter < _maxRetryDelay ? retryAfter : _maxRetryDelay;
            }
        }

        return delay;
    }

    /// <summary>
    /// Called before retrying the operation execution. Resets the Hrana stream token so the retried
    /// attempt always starts from a fresh session instead of replaying a stale or closed baton.
    /// </summary>
    protected override void OnRetry()
    {
        Dependencies.CurrentContext.Context.GetService<ITursoRelationalConnection>().ResetStream();

        base.OnRetry();
    }
}
