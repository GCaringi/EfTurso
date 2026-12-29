using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
namespace EfTurso.Database.Infrastructure;
#else
namespace EfTurso.Infrastructure;
#endif

/// <summary>
/// Provider-specific relational connection for Turso/libSQL.
///
/// Registered as the concrete implementation behind <see cref="IRelationalConnection"/> for this
/// provider (same pattern as <c>ISqliteRelationalConnection</c> in the Sqlite provider), so that
/// provider code can depend on the Turso type without casting.
/// </summary>
public interface ITursoRelationalConnection : IRelationalConnection
{
    /// <summary>
    /// Discards the Hrana stream of the underlying connection, if there is one, so the next statement starts a fresh
    /// session. The retry strategy calls it between attempts so a retry never replays a stale or closed stream.
    /// </summary>
    void ResetStream();

    /// <summary>
    /// Begins a transaction that takes the write lock at once. Applications use
    /// <c>Database.BeginImmediateTransaction()</c>.
    /// </summary>
    IDbContextTransaction BeginImmediateTransaction();

    /// <inheritdoc cref="BeginImmediateTransaction"/>
    Task<IDbContextTransaction> BeginImmediateTransactionAsync(CancellationToken cancellationToken = default);
}
