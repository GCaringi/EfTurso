using System.Data.Common;

namespace EfTurso.Client;

/// <summary>
/// <see cref="DbProviderFactory" /> of the Turso provider, for code that creates ADO.NET objects through a factory
/// (<see cref="DbProviderFactories" />, Dapper-style helpers, factory-based ORMs).
/// </summary>
/// <remarks>
/// Register it once at startup to resolve it by invariant name:
/// <c>DbProviderFactories.RegisterFactory("EfTurso.Client", TursoFactory.Instance);</c>
/// </remarks>
public sealed class TursoFactory : DbProviderFactory
{
    /// <summary>The only instance (the member name <c>Instance</c> is what <see cref="DbProviderFactories" /> looks for).</summary>
    public static readonly TursoFactory Instance = new();

    private TursoFactory()
    {
    }

    /// <inheritdoc />
    public override DbCommand CreateCommand() => new TursoCommand();

    /// <inheritdoc />
    public override DbConnection CreateConnection() => new TursoConnection();

    /// <inheritdoc />
    public override DbConnectionStringBuilder CreateConnectionStringBuilder() => new TursoConnectionStringBuilder();

    /// <inheritdoc />
    public override DbParameter CreateParameter() => new TursoParameter();

    /// <inheritdoc />
    public override bool CanCreateBatch => true;

    /// <inheritdoc />
    public override DbBatch CreateBatch() => new TursoBatch();

    /// <inheritdoc />
    public override DbBatchCommand CreateBatchCommand() => new TursoBatchCommand();
}
