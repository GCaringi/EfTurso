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
}
