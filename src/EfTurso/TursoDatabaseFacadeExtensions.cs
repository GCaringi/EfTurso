#if TURSO_DATABASE
using Microsoft.EntityFrameworkCore;
#endif
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

#if TURSO_DATABASE
// Not in Microsoft.EntityFrameworkCore: with EfTurso in the same application the calls would be ambiguous.
namespace EfTurso.Database;
#else
// ReSharper disable once CheckNamespace
namespace Microsoft.EntityFrameworkCore;
#endif

/// <summary>
/// Turso/libSQL specific extension methods for <see cref="DatabaseFacade"/> (<c>context.Database</c>).
/// </summary>
public static class TursoDatabaseFacadeExtensions
{
    /// <summary>
    /// Begins a transaction that takes the write lock at once (<c>BEGIN IMMEDIATE</c>), for one that reads and then writes
    /// what depends on it. With <c>BeginTransaction</c> the first write fails with <c>SQLITE_BUSY</c> if another
    /// connection has written since the first read. Here the other writers wait until the transaction ends, so keep it
    /// short. It costs one request more.
    /// </summary>
    /// <param name="database">The facade of a context configured with <c>UseTurso</c>.</param>
    /// <returns>The transaction.</returns>
    /// <exception cref="InvalidOperationException">The context does not use the Turso provider, or has a transaction already.</exception>
    public static IDbContextTransaction BeginImmediateTransaction(this DatabaseFacade database)
        => database.CreateExecutionStrategy().Execute(GetConnection(database), connection => connection.BeginImmediateTransaction());

    /// <inheritdoc cref="BeginImmediateTransaction"/>
    /// <param name="database">The facade of a context configured with <c>UseTurso</c>.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public static Task<IDbContextTransaction> BeginImmediateTransactionAsync(
        this DatabaseFacade database, CancellationToken cancellationToken = default)
        => database.CreateExecutionStrategy().ExecuteAsync(
            GetConnection(database), (connection, token) => connection.BeginImmediateTransactionAsync(token), cancellationToken);

    private static ITursoRelationalConnection GetConnection(DatabaseFacade database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return database.GetService<IDbContextTransactionManager>() as ITursoRelationalConnection
            ?? throw new InvalidOperationException($"BeginImmediateTransaction needs a context configured with {TursoConnectionGuard.UseMethod}.");
    }
}
