using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;

#if TURSO_DATABASE
namespace EfTurso.Database.Update.Internal;
#else
namespace EfTurso.Update.Internal;
#endif

/// <summary>
/// Creates the batches of <c>SaveChanges</c>. The Sqlite provider puts one row in each, which is right for a local file
/// but costs one HTTP round trip per row here (#143).
/// </summary>
public class TursoModificationCommandBatchFactory : IModificationCommandBatchFactory
{
    /// <summary>
    /// The number of rows in a batch when <c>MaxBatchSize</c> is not set. Measured on Turso Cloud with 1,000 inserts:
    /// about 550 ms with 100 rows per batch, 300 with 250, 240 with 500 and 225 with 1,000, so more gains nothing.
    /// </summary>
    public const int DefaultMaxBatchSize = 500;

    private readonly RelationalCommandBuilderDependencies _commandDependencies;
    private readonly int _maxBatchSize;

    /// <summary>
    /// This is an internal API that supports the EfTurso infrastructure and not
    /// subject to the same compatibility standards as public APIs.
    /// </summary>
    public TursoModificationCommandBatchFactory(
        ModificationCommandBatchFactoryDependencies dependencies,
        RelationalCommandBuilderDependencies commandDependencies,
        IDbContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Dependencies = dependencies;
        _commandDependencies = commandDependencies;
        _maxBatchSize = RelationalOptionsExtension.Extract(options).MaxBatchSize ?? DefaultMaxBatchSize;
    }

    /// <summary>
    /// Relational provider-specific dependencies for this service.
    /// </summary>
    protected virtual ModificationCommandBatchFactoryDependencies Dependencies { get; }

    /// <inheritdoc />
    public virtual ModificationCommandBatch Create()
        => new TursoModificationCommandBatch(Dependencies, _commandDependencies, _maxBatchSize);
}
