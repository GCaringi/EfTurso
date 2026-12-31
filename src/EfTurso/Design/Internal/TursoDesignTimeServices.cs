// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Sqlite.Design.Internal;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

#if TURSO_DATABASE
namespace EfTurso.Database.Design.Internal;
#else
namespace EfTurso.Design.Internal;
#endif

/// <summary>
/// Design-time services for the Turso provider (used by <c>dotnet ef</c>).
///
/// Everything that can be inherited from the Sqlite provider is
/// reused as-is, so the Sqlite annotation/code generation (e.g. <c>Sqlite:Autoincrement</c>
/// for integer primary keys) is preserved in generated migrations instead of being dropped.
/// Only <c>dotnet ef dbcontext scaffold</c> needs its own services: one reads the schema through a Turso
/// connection, another writes <c>UseTurso</c> in the generated context (#152), the third knows the type of a vector (#281),
/// and in <c>EfTurso</c> the last one writes <c>IsVectorIndex</c> (#282).
/// </summary>
public sealed class TursoDesignTimeServices : IDesignTimeServices
{
    /// <inheritdoc />
    public void ConfigureDesignTimeServices(IServiceCollection serviceCollection)
    {
        // The Sqlite services are added only where nothing is registered yet.
        serviceCollection
            .AddSingleton<IRelationalTypeMappingSource, TursoTypeMappingSource>()
#if !TURSO_DATABASE
            .AddSingleton<IAnnotationCodeGenerator, TursoAnnotationCodeGenerator>()
#endif
            .AddSingleton<IDatabaseModelFactory, TursoDatabaseModelFactory>()
            .AddSingleton<IProviderConfigurationCodeGenerator, TursoCodeGenerator>();
        new SqliteDesignTimeServices().ConfigureDesignTimeServices(serviceCollection);
    }
}
