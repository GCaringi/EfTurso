using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Turso.Data;
using Turso.EntityFrameworkCore.Storage.Internal;

namespace Turso.EntityFrameworkCore.Storage;

/// <summary>
/// An <see cref="IExecutionStrategy"/> implementation for retrying failed executions on transient
/// Turso Cloud failures: network errors, HTTP timeouts, throttling (429) and server errors (5xx).
///
/// Enabled via <c>UseTurso(o =&gt; o.EnableRetryOnFailure())</c> — the equivalent of SQL Server's
/// <c>EnableRetryOnFailure</c> for Turso.
/// </summary>
/// <remarks>
/// The service lifetime is <see cref="ServiceLifetime.Scoped"/>. Each <see cref="DbContext"/>
/// instance uses its own instance of this service.
/// </remarks>
public class TursoRetryingExecutionStrategy : ExecutionStrategy
{
    /// <summary>
    /// Creates a new instance of <see cref="TursoRetryingExecutionStrategy"/>.
    /// </summary>
    /// <remarks>Default values of 6 for the maximum retry count and 30 seconds for the maximum delay are used.</remarks>
    /// <param name="context">The context on which the operations will be invoked.</param>
    public TursoRetryingExecutionStrategy(DbContext context)
        : this(context, DefaultMaxRetryCount)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="TursoRetryingExecutionStrategy"/>.
    /// </summary>
    /// <remarks>Default values of 6 for the maximum retry count and 30 seconds for the maximum delay are used.</remarks>
    /// <param name="dependencies">Parameter object containing service dependencies.</param>
    public TursoRetryingExecutionStrategy(ExecutionStrategyDependencies dependencies)
        : this(dependencies, DefaultMaxRetryCount)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="TursoRetryingExecutionStrategy"/>.
    /// </summary>
    /// <remarks>A default value of 30 seconds for the maximum delay is used.</remarks>
    /// <param name="context">The context on which the operations will be invoked.</param>
    /// <param name="maxRetryCount">The maximum number of retry attempts.</param>
    public TursoRetryingExecutionStrategy(DbContext context, int maxRetryCount)
        : this(context, maxRetryCount, DefaultMaxDelay)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="TursoRetryingExecutionStrategy"/>.
    /// </summary>
    /// <remarks>A default value of 30 seconds for the maximum delay is used.</remarks>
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
    }

    /// <summary>
    /// Creates a new instance of <see cref="TursoRetryingExecutionStrategy"/>.
    /// </summary>
    /// <param name="dependencies">Parameter object containing service dependencies.</param>
    /// <param name="maxRetryCount">The maximum number of retry attempts.</param>
    /// <param name="maxRetryDelay">The maximum delay between retries.</param>
    public TursoRetryingExecutionStrategy(ExecutionStrategyDependencies dependencies, int maxRetryCount, TimeSpan maxRetryDelay)
        : base(dependencies, maxRetryCount, maxRetryDelay)
    {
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
    /// Called before retrying the operation execution. Resets the Hrana stream token so the retried
    /// attempt always starts from a fresh session instead of replaying a stale or closed baton.
    /// </summary>
    protected override void OnRetry()
    {
        (Dependencies.CurrentContext.Context.Database.GetDbConnection() as TursoConnection)?.ResetStream();

        base.OnRetry();
    }
}
