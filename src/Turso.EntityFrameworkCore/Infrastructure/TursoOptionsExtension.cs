using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Turso.EntityFrameworkCore.Infrastructure;

/// <summary>
/// Options extension for Turso/libSQL.
/// Registered by <c>UseTurso()</c> on <see cref="DbContextOptionsBuilder"/>.
/// </summary>
public class TursoOptionsExtension : IDbContextOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    /// <summary>
    /// The connection string or server URL for Turso/libSQL.
    /// </summary>
    public string? ConnectionString { get; }

    public TursoOptionsExtension(string? connectionString)
    {
        ConnectionString = connectionString;
    }

    public DbContextOptionsExtensionInfo Info
        => _info ??= new ExtensionInfo(this);

    public void ApplyServices(IServiceCollection services)
    {
        // Register Turso-specific services.
        // This method is called by EF Core to add the provider's services
        // to the internal service container.
        services.AddEntityFrameworkTurso();
    }

    public void Validate(IDbContextOptions options)
    {
        // Validate that a connection string or server is configured.
        if (string.IsNullOrWhiteSpace(ConnectionString))
        {
            throw new InvalidOperationException(
                "A connection string must be configured when using UseTurso(). "
                + "Use UseTurso(connectionString) or set it on DbContext.OnConfiguring.");
        }
    }

    private sealed class ExtensionInfo : DbContextOptionsExtensionInfo
    {
        public ExtensionInfo(IDbContextOptionsExtension extension)
            : base(extension) { }

        public override int GetServiceProviderHashCode() => 0;

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other)
            => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
        {
            debugInfo["Turso:ConnectionString"] =
                (Extension is TursoOptionsExtension opts) ? $"{opts.ConnectionString?[..Math.Min(20, opts.ConnectionString?.Length ?? 0)]}..." : "(none)";
        }

        public override bool IsDatabaseProvider => true;

        public override string LogFragment => "Turso/libSQL";
    }
}
