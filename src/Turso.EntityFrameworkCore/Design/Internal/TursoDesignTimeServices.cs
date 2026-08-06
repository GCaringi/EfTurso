using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Sqlite.Design.Internal;
using Microsoft.Extensions.DependencyInjection;

namespace Turso.EntityFrameworkCore.Design.Internal;

/// <summary>
/// Design-time services for the Turso provider (used by <c>dotnet ef</c>).
///
/// Mirrors AGENT_TURSO.md §2: everything that can be inherited from the Sqlite provider is
/// reused as-is, so the Sqlite annotation/code generation (e.g. <c>Sqlite:Autoincrement</c>
/// for integer primary keys) is preserved in generated migrations instead of being dropped.
/// </summary>
public class TursoDesignTimeServices : IDesignTimeServices
{
    /// <inheritdoc />
    public void ConfigureDesignTimeServices(IServiceCollection services)
        => new SqliteDesignTimeServices().ConfigureDesignTimeServices(services);
}
