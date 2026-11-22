// EF1001 is suppressed in this file on purpose: the provider reuses internal types of
// Microsoft.EntityFrameworkCore.Sqlite (the whole Sqlite translation and migrations layer) instead of
// copying them. The suppression is limited to this file, so a new EF1001 anywhere else stays visible.
// The dependency is pinned to a version range (EfCoreVersion in EfTurso.csproj) and the weekly
// "EF Core latest patch" workflow plus the service parity test catch upstream changes (#22).
#pragma warning disable EF1001

using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Sqlite.Design.Internal;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.Design.Internal;

/// <summary>
/// Design-time services for the Turso provider (used by <c>dotnet ef</c>).
///
/// Everything that can be inherited from the Sqlite provider is
/// reused as-is, so the Sqlite annotation/code generation (e.g. <c>Sqlite:Autoincrement</c>
/// for integer primary keys) is preserved in generated migrations instead of being dropped.
/// </summary>
public sealed class TursoDesignTimeServices : IDesignTimeServices
{
    /// <inheritdoc />
    public void ConfigureDesignTimeServices(IServiceCollection serviceCollection)
        => new SqliteDesignTimeServices().ConfigureDesignTimeServices(serviceCollection);
}
