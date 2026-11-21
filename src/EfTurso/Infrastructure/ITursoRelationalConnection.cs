using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.Infrastructure;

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
}
