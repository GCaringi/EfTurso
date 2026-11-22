using System.Data.Common;
using EfTurso.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.Infrastructure;

/// <summary>
/// EF Core relational connection for Turso/libSQL.
///
/// This is the single replacement point of the provider: instead of
/// hand-rolling <see cref="IRelationalConnection"/> (command management, transactions,
/// connection lifecycle, ambient transactions), we inherit all of that from
/// <see cref="RelationalConnection"/> and only override <see cref="CreateDbConnection"/> to
/// return a <see cref="TursoConnection"/> (Hrana protocol over HTTP).
/// </summary>
public class TursoRelationalConnection : RelationalConnection, ITursoRelationalConnection
{
    /// <summary>
    /// Creates a new Turso relational connection.
    /// </summary>
    /// <param name="dependencies">Parameter object containing dependencies for this service.</param>
    public TursoRelationalConnection(RelationalConnectionDependencies dependencies)
        : base(dependencies)
    {
        var relationalOptions = RelationalOptionsExtension.Extract(dependencies.ContextOptions);
        if (relationalOptions?.Connection is not null
            && relationalOptions.Connection is not TursoConnection)
        {
            throw new NotSupportedException(
                $"UseTurso(DbConnection) requires a EfTurso.Data.TursoConnection, but a {relationalOptions.Connection.GetType().Name} was provided.");
        }
    }

    /// <inheritdoc />
    public virtual void ResetStream()
        => (DbConnection as TursoConnection)?.ResetStream();

    /// <inheritdoc />
    protected override DbConnection CreateDbConnection()
    {
        var factory = RelationalOptionsExtension.Extract(Dependencies.ContextOptions) is TursoOptionsExtension { HttpClientFactory: { } create }
            ? create
            : null;
        var connection = new TursoConnection(GetValidatedConnectionString());
        if (factory is not null)
        {
            connection.HttpClient = factory();
        }

        return connection;
    }
}
