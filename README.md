# Turso.EntityFrameworkCore

**Entity Framework Core 10 provider for Turso/libSQL.**

[![NuGet](https://img.shields.io/nuget/v/Turso.EntityFrameworkCore)](https://www.nuget.org/packages/Turso.EntityFrameworkCore/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

> **Disclaimer:** This is a community project, not officially affiliated with Turso. It is developed independently following the [Hrana protocol specification](https://docs.turso.tech/reference/hrana) and the libSQL ecosystem.

---

## Installation

```shell
dotnet add package Turso.EntityFrameworkCore
```

## Quick Start

```csharp
using Microsoft.EntityFrameworkCore;
using Turso.EntityFrameworkCore;

var optionsBuilder = new DbContextOptionsBuilder<BlogDbContext>();
optionsBuilder.UseTurso("Server=https://<database>-<organization>.turso.io;Token=<auth-token>");

using var db = new BlogDbContext(optionsBuilder.Options);
await db.Database.EnsureCreatedAsync();

var user = await db.Users
    .Include(u => u.UserDetail)
    .FirstOrDefaultAsync(u => u.Id == 1);

Console.WriteLine(user?.Name ?? "Not found");

public class BlogDbContext : DbContext
{
    public BlogDbContext(DbContextOptions<BlogDbContext> options) : base(options) { }
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.UserDetail)
                  .WithOne(e => e.User)
                  .HasForeignKey<UserDetail>(e => e.UserId);
        });
    }
}
```

## Supported Features

See the **[Translation Status](docs/TRANSLATION_STATUS.md)** page for the current state of LINQ query translation and EF Core feature support.

## Requirements

- .NET 10
- Entity Framework Core 10
- A [Turso Cloud](https://turso.tech) database and its auth token

> **Environment:** this project targets **Turso Cloud only** — there is no local `sqld`/Docker workflow yet (tracked in [#2](https://github.com/GCaringi/Turso.EntityFrameworkCore/issues/2)). Run the functional/conformance tests against a real Turso Cloud database via `test/protocol/run-cloud-tests.ps1` (reads credentials from `test/protocol/.env`, never leaves them set in your shell).

## Architecture

This provider takes advantage of the ~99% SQL compatibility between libSQL and SQLite. Rather than reinventing LINQ translation, type mapping, and migrations SQL generation from scratch, it **inherits** those layers from `Microsoft.EntityFrameworkCore.Sqlite` and replaces only the **connection/protocol layer** via the Hrana protocol over HTTP.

| Layer | Source |
|---|---|
| LINQ → SQL translation | Inherited from Sqlite |
| Type mapping | Inherited from Sqlite |
| SQL generation & migrations | Inherited from Sqlite |
| Connection / protocol | `Turso.Data` (Hrana over HTTP) |
| EF Core integration | `Turso.EntityFrameworkCore` |

## Project Structure

```
/src
  Turso.Data/                        # ADO.NET layer (System.Data.Common)
  Turso.EntityFrameworkCore/          # EF Core provider
/test
  Turso.Data.Tests/
  Turso.EntityFrameworkCore.FunctionalTests/
/samples
  Turso.Sample.Blog/                  # Console demo (User/UserDetail/Post)
  Turso.Sample.Api/                   # ASP.NET Core minimal API demo (1:1, 1:n, n:1, n:n + migrations)
```

## Development Roadmap

See [AGENT_TURSO.md](AGENT_TURSO.md) for the full development plan and architectural decisions.

## Branch Flow

- `master` — production/stable, the default branch.
- `pre-prod` — release candidate / staging.
- `qa` — test/verification environment.
- `dev` — integration/development; new work lands here first.

Flow: `dev` → `qa` → `pre-prod` → `master`.

## Resources

- [Turso Documentation](https://docs.turso.tech)
- [Hrana Protocol Specification](https://docs.turso.tech/reference/hrana)

## Contributing

Please read [AGENT_TURSO.md](AGENT_TURSO.md) before contributing — it contains the architectural decisions and development conventions for this project.

## License

MIT — see [LICENSE](LICENSE).
