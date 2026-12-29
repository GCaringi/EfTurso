using System.Data.Common;
using EfTurso.Client;
using EfTurso.Data;

namespace EfTurso.Infrastructure;

/// <summary>The one check, with the one message, for a <see cref="DbConnection"/> given to <c>UseTurso</c>.</summary>
internal static class TursoConnectionGuard
{
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The connection is not a <see cref="TursoConnection"/>.</exception>
    internal static void Require(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (connection is not TursoConnection turso)
        {
            throw new NotSupportedException(
                $"UseTurso(DbConnection) requires an {typeof(TursoConnection).FullName}, but a {connection.GetType().Name} was provided.");
        }

        // One that the application created with its constructor can only reach a server.
        turso.Engine ??= SqliteEngine.Instance;
    }
}
