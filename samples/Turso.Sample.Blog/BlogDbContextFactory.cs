using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Turso.Sample.Blog;

/// <summary>
/// Design-time factory for <see cref="BlogDbContext"/>, used by `dotnet ef` to build the
/// context without running the console app:
///
///   dotnet ef migrations add InitialCreate --project samples/Turso.Sample.Blog
///   dotnet ef database update       --project samples/Turso.Sample.Blog
///
/// <c>migrations add</c> never connects to the database, so the placeholder Server/Token are
/// enough for it; <c>database update</c> requires real TURSO_URL/TURSO_TOKEN (see Program.cs).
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
