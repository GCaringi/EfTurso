using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Turso.EntityFrameworkCore.Infrastructure;

/// <summary>
/// Options extension for Turso/libSQL, registered by <c>UseTurso()</c> on
/// <see cref="DbContextOptionsBuilder"/>.
///
/// Inherits all relational option plumbing (connection string, command timeout, batch sizes,
/// migrations history table, ...) from <see cref="RelationalOptionsExtension"/>, exactly like
/// the Sqlite provider does; the only Turso-specific surface is the service registration in
/// <see cref="ApplyServices"/>.
/// </summary>
public class TursoOptionsExtension : RelationalOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    /// <summary>
    /// Creates a new set of Turso options with default values.
    /// </summary>
    public TursoOptionsExtension()
    {
    }

    /// <summary>
    /// Creates a copy of an existing set of Turso options. Used by <see cref="Clone"/>.
    /// </summary>
    protected TursoOptionsExtension(TursoOptionsExtension copyFrom)
        : base(copyFrom)
    {
    }

    /// <inheritdoc />
    public override DbContextOptionsExtensionInfo Info
        => _info ??= new ExtensionInfo(this);

    /// <inheritdoc />
    protected override RelationalOptionsExtension Clone()
        => new TursoOptionsExtension(this);

    /// <inheritdoc />
    public override void ApplyServices(IServiceCollection services)
        => services.AddEntityFrameworkTurso();

    private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : RelationalExtensionInfo(extension)
    {
        private new TursoOptionsExtension Extension
            => (TursoOptionsExtension)base.Extension;

        public override bool IsDatabaseProvider
            => true;

        // TODO: only checks the type, not option values (unlike RelationalExtensionInfo subclasses
        // in other providers). Harmless today since this extension stores no Turso-specific options
        // beyond what the base class already compares, but revisit once one is added. Deferred as a
        // future enhancement.
        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other)
            => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
            => debugInfo["Turso"] = "1";
    }
}
