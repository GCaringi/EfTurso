using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Turso.EntityFrameworkCore.FunctionalTests;

/// <summary>
/// Design-time factory for the test <see cref="BlogDbContext"/>, used by `dotnet ef` to
/// generate the migrations that <see cref="MigrationsTests"/> applies against Turso Cloud:
///
///   dotnet ef migrations add InitialCreate \
///       --project test/Turso.EntityFrameworkCore.FunctionalTests \
///       --startup-project samples/Turso.Sample.Blog
///
/// <c>migrations add</c> never connects to the database, so the placeholder Server/Token are
/// enough; applying the migrations requires real TURSO_URL/TURSO_TOKEN (CloudFact).
/// </summary>
public class BlogDbContextFactory : IDesignTimeDbContextFactory<BlogDbContext>
{
    public BlogDbContext CreateDbContext(string[] args)
    {
        var server = Environment.GetEnvironmentVariable("TURSO_URL") ?? "https://design-time.invalid";
        var token = Environment.GetEnvironmentVariable("TURSO_TOKEN") ?? "design-time-token";

        var options = new DbContextOptionsBuilder<BlogDbContext>()
            .UseTurso($"Server={server};Token={token}")
            .Options;

        return new BlogDbContext(options);
    }
}
