<div align="center">

<img src="assets/icon_final_512.png" alt="EfTurso" width="96" />

# EfTurso

**Entity Framework Core 10 provider for [Turso](https://turso.tech) / libSQL. Write LINQ, not HTTP.**

[![NuGet Version](https://img.shields.io/nuget/v/EfTurso?label=NuGet&color=512BD4)](https://www.nuget.org/packages/EfTurso/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/EfTurso?label=Downloads&color=success)](https://www.nuget.org/packages/EfTurso/)
[![CI](https://github.com/GCaringi/EfTurso/actions/workflows/ci.yml/badge.svg)](https://github.com/GCaringi/EfTurso/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://github.com/GCaringi/EfTurso/blob/master/LICENSE)

Keep using `DbContext`, `Include`, `Where` and migrations exactly as you know them.
Under the hood, the provider talks to Turso Cloud over the [Hrana protocol](https://github.com/tursodatabase/libsql/blob/main/docs/HRANA_3_SPEC.md).

> **Pre-release (`10.0.1-beta`):** usable and tested against Turso Cloud, but the API may still change and it is not recommended for production yet. It follows [Semantic Versioning](#versioning): until the first stable `10.x` version, any release can contain breaking changes, listed in the [changelog](https://github.com/GCaringi/EfTurso/blob/master/CHANGELOG.md). What works and what does not is on the [compatibility page](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md). Feedback and bug reports are very welcome.
>
> **Disclaimer:** community project, not officially affiliated with Turso. Built independently on the public Hrana protocol spec and the libSQL ecosystem.

</div>

---

## Why this provider

- **Familiar.** Your existing EF Core code, LINQ queries and migrations work as they do with any other provider.
- **Light.** The connection to a server uses no native library: everything goes over HTTPS to your Turso database.
- **Local files too.** `UseTurso("Data Source=app.db")` opens a SQLite file without a server, for development and tests ([Local SQLite files](#local-sqlite-files)).
- **Turso Database too.** The package `EfTurso.Database` opens local files of the new engine of Turso, written in Rust ([Turso Database](#turso-database)). Experimental.
- **Built on the Sqlite provider.** LINQ translation, type mapping and migration SQL come from the EF Core Sqlite provider. EfTurso adds the connection over HTTP and adapts what a remote database needs, such as batching, the migration lock and the functions the server does not have.

## Contents

- [Installation](#installation)
- [Quick Start](#quick-start)
- [Known limits](#known-limits)
- [Versioning](#versioning)
- [Guide](#guide)
- [Requirements](#requirements)
- [LINQ and EF Core compatibility](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md)
- [Architecture](#architecture)
- [Project Structure](#project-structure)
- [Resources](#resources)
- [Contributing](#contributing)

## Installation

| Your database | Package | Call |
| --- | --- | --- |
| Turso Cloud, or a local `sqld` | `EfTurso` | `UseTurso("Server=https://...;Token=...")` |
| A SQLite file | `EfTurso` | `UseTurso("Data Source=app.db")` |
| A [Turso Database](#turso-database) file, the engine written in Rust (experimental) | `EfTurso.Database` | `UseTursoDatabase("Data Source=app.db")` |
| Turso Database on Turso Cloud (`turso db create --tursodb`, experimental) | `EfTurso.Database` | `UseTursoDatabase("Server=turso://...;Token=...")` |

Without EF Core, the ADO.NET packages underneath are `EfTurso.Client` (servers only, no native library), `EfTurso.Data` (SQLite files too) and `EfTurso.Database.Data` (Turso Database files too).

```shell
dotnet add package EfTurso --version 10.0.1-beta
```

Use a `10.x` version with .NET 10 and an `11.x` version with .NET 11. Every published version is currently a pre-release, so the version has to be written out. Do not use `--prerelease`: it takes the highest version, and on .NET 10 an `11.x` package fails to install with `NU1202`. See [Versioning](#versioning).

You need a Turso database and a token for it. With the [Turso CLI](https://docs.turso.tech/cli/introduction):

```shell
turso db create my-database
turso db show my-database --url          # https://my-database-<organization>.turso.io
turso db tokens create my-database       # the auth token
```

To try the provider without an account or a server, use a [local file](#local-sqlite-files). Any `libsql-server` (`sqld`) that supports Hrana 3 works too: `http://localhost:8080` is accepted without a token (plain `http` is only allowed for loopback hosts). The repository has a ready `docker-compose.yml`, see [CONTRIBUTING.md](https://github.com/GCaringi/EfTurso/blob/master/CONTRIBUTING.md).

## Quick Start

A complete program: it creates the tables, saves a user with a related row, and reads it back with `Include`. It uses two environment variables for the database URL and the token, so no secret ends up in the code.

```csharp
using Microsoft.EntityFrameworkCore;

// https://<database>-<organization>.turso.io and its auth token.
var url = Environment.GetEnvironmentVariable("TURSO_URL")!;
var token = Environment.GetEnvironmentVariable("TURSO_TOKEN")!;

var options = new DbContextOptionsBuilder<BlogDbContext>()
    .UseTurso($"Server={url};Token={token}")
    .Options;

await using var db = new BlogDbContext(options);
await db.Database.EnsureCreatedAsync();

db.Users.Add(new User { Name = "Ada", Detail = new UserDetail { Bio = "Wrote the first program." } });
await db.SaveChangesAsync();

var ada = await db.Users
    .Include(u => u.Detail)
    .FirstAsync(u => u.Name == "Ada");

Console.WriteLine($"{ada.Name}: {ada.Detail?.Bio}");   // Ada: Wrote the first program.

public class User
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public UserDetail? Detail { get; set; }
}

public class UserDetail
{
    public int Id { get; set; }
    public string Bio { get; set; } = "";
    public int UserId { get; set; }
    public User User { get; set; } = null!;
}

public class BlogDbContext(DbContextOptions<BlogDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
}
```

`UseTurso` is in the `Microsoft.EntityFrameworkCore` namespace, so that one `using` is enough. `EnsureCreatedAsync` is fine for a first try; for a real application use [migrations](https://learn.microsoft.com/ef/core/managing-schemas/migrations/) (`dotnet ef migrations add`, then `Database.MigrateAsync()`, see [Migration lock](#migration-lock)). What to expect from queries and what is not translated is on the [compatibility page](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md).

### ASP.NET Core

Keep the connection string out of the code, for example in the user secrets during development:

```shell
dotnet user-secrets init
dotnet user-secrets set ConnectionStrings:Turso "Server=https://<db>-<org>.turso.io;Token=<token>"
```

Then register the context (the same `BlogDbContext` as above) and inject it:

```csharp
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<BlogDbContext>(options =>
    options.UseTurso(builder.Configuration.GetConnectionString("Turso")!));

var app = builder.Build();

app.MapGet("/users", (BlogDbContext db) =>
    db.Users.Select(u => new { u.Id, u.Name }).ToListAsync());

app.Run();
```

In production set the environment variable `ConnectionStrings__Turso`, or use the secret store of your host.

## Known limits

The limits come from SQLite (EfTurso inherits its query translation) and from talking to a remote server. The full list, by area and checked against the conformance suite, is on the [compatibility page](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md). The ones that matter most:

- **No `APPLY`.** A correlated collection or a `SelectMany` that needs `CROSS APPLY` / `OUTER APPLY` fails with `Translating this query requires the SQL APPLY operation, which is not supported on SQLite.` Rewrite it with a `Join`, or load in two queries.
- **`decimal` is stored exactly (as TEXT) but computed as a double** in queries: arithmetic, comparisons and `Sum` / `Average` / `Min` / `Max` keep about 15 significant digits. On a local file `UseExactDecimals()` keeps them all. See [Decimal precision](#decimal-precision).
- **`float` compared with a constant can give wrong rows**, without an error: `s.Value == 0.1f` finds nothing. Compare with a variable instead. It comes from the Sqlite provider, see [`float` constants](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md#float-constants).
- **No user-defined functions.** Turso Cloud cannot register them, so the `ef_*` functions of the Sqlite provider are rewritten to plain SQL, and anything that would need one fails clearly.
- **Transactions are `Serializable`**, one at a time per connection, and a write from another connection waits for an open write transaction to finish. Turso Cloud rolls back a transaction that sends nothing for more than 10 seconds. Keep transactions short (see [Transactions and savepoints](#transactions-and-savepoints)).
- **Prefer the async API.** The synchronous methods send a real synchronous request, but the calling thread is held for the whole round trip to the server.
- **EF Core 10.0.x only.** The provider uses internals of the Sqlite provider, so it is limited to the range `[10.0.10, 10.1.0)`.

## Versioning

EfTurso follows [Semantic Versioning](https://semver.org/), and every release so far is a pre-release (`-alpha`, then `-beta`). Until the first stable `10.x` version, any release can contain breaking changes; they are listed under "Changed" in the [changelog](https://github.com/GCaringi/EfTurso/blob/master/CHANGELOG.md), and the NuGet packages need an explicit `--version`.

The major version follows EF Core since `10.0.0-alpha.1`, the version after `0.0.7-alpha`: `10.x` is for .NET 10 and EF Core 10, `11.x` is for .NET 11 and EF Core 11. The two are developed in parallel, and a change made only for `11.x` does not affect `10.x`.

## Guide

Settings and behavior you will want to know about once the first program runs.

### Connection string

The connection string accepts `Server`, `Token` (or `AuthToken`) and `Database`. `Data Source` names a [local file](#local-sqlite-files) instead of a server; the address of a server is accepted there too. Values containing `;` can be quoted (`Token="..."`). An unknown key such as a typo (`Tokem=...`) throws an `ArgumentException` when the connection is opened instead of silently connecting without a token. `TursoConnectionStringBuilder.ToString()` masks the token; use its `ConnectionString` property for the real value. Other keys, all optional: `ConnectTimeout`, `ConnectionLifetime` and `MaxResponseSize` (see [Retries on transient failures](#retries-on-transient-failures)), and `Streaming` (see [Reading large results](#reading-large-results)). The case of a key and the spaces in it do not matter.

These options change how the database is opened and how values are stored. Without them everything works as described in the rest of this page.

| Key | Values (the first is the default) | Local file | Server | EF Core |
| --- | --- | --- | --- | --- |
| `Mode` | `ReadWriteCreate`, `ReadWrite` and `ReadOnly` (the file has to exist), `Memory` (without `Data Source`) | Yes | Refused: use a read-only token | Yes |
| `Default Timeout` | `100`; seconds for the commands that do not set their own, `0` = no limit | Yes | Yes | Yes |
| `Foreign Keys` | `True`, `False` | Yes | Yes, see below | Yes |
| `Guid Format` | `Text`, `Blob` (the 16 bytes of `Guid.ToByteArray()`) | Yes | Yes | Refused |
| `DateTime Format` | `Text`, `JulianDay`, `UnixSeconds`, `UnixMilliseconds` | Yes | Yes | Refused |
| `DateTime Kind` | `Unspecified`, `Utc`, `Local` | Yes | Yes | Refused |

- An option that does not apply, or a wrong value, throws an `ArgumentException` when the connection is opened.
- The last three are for a database that already has its own formats, read and written with ADO.NET. **EF Core refuses them** with a `NotSupportedException` at the first command: it writes values into its SQL, and translates the functions on dates, only for the default formats, so a query would not find what was saved. There, set a value converter on the property: `HasConversion<byte[]>()` stores a `Guid` as `Guid Format=Blob` does.
- `Guid.ToByteArray()` does not have the bytes in the order of the text. Many programs that are not written in .NET store them in that order: `Blob` would read a different `Guid` there, without an error.
- `DateTime Format` is for `DateTime` and `DateTimeOffset`. The numbers count from an instant in UTC: the offset is not kept, `JulianDay` and `UnixMilliseconds` keep the milliseconds and `UnixSeconds` the seconds. The column needs a numeric type, because one declared `TEXT` turns the number into text.
- `DateTime Kind` says what the dates in the database are. A `DateTime` of the other kind is converted when it is written, one without a kind is taken as it is, and what is read has that kind.
- With `Mode=ReadOnly` the engines may still create their own files next to the database. On a Turso Database file it is `PRAGMA query_only`, which SQL can turn off again. `EnsureDeleted` refuses to delete the file.
- On a server, libSQL enforces the foreign keys by itself, and gets no extra statement. Turso Database leaves them off, so `UseTursoDatabase` and `TursoDatabaseDataSource` turn them on, and so does any connection with a `turso://` address. **`UseTurso`, or a `TursoConnection` alone, with an `https://` address of a server that runs Turso Database does not turn them on, without an error**: use `EfTurso.Database`, or write `Foreign Keys=True`. A value written in the connection string is always sent.
- With `Foreign Keys=False` on a local file, a migration that rebuilds a table turns them on until the connection is closed, because EF Core ends it with `PRAGMA foreign_keys = 1`.

### Local SQLite files

`Data Source` with a path opens a SQLite file inside the application, without a server, a token or a quota: for development, for tests, or for an application that keeps its data on the device. LINQ, `SaveChanges`, migrations and errors go through the same code as with a server.

```csharp
options.UseTurso("Data Source=app.db");
```

With ADO.NET alone use the package `EfTurso.Data`:

```csharp
await using var source = new TursoSqliteDataSource("Data Source=app.db");
await using var connection = await source.OpenConnectionAsync();
```

- The file is created if it does not exist, but not its folder. `EnsureCreated`, `EnsureDeleted`, `Migrate` and `dotnet ef dbcontext scaffold` work on it. A relative path starts from the current directory of the process.
- `Data Source=:memory:` is a database that lives as long as its connection. EF Core closes the connection after each operation, so give `UseTurso` a connection that you keep open: `new TursoSqliteDataSource("Data Source=:memory:").CreateConnection()`, then `Open()`.
- A new file uses the WAL mode, in which readers and the writer do not wait for each other; the mode of an existing file is not changed. Foreign keys are enforced, as on a server.
- One connection writes at a time. The others wait up to 5 seconds, or up to the command timeout if it is shorter, and then fail with `SQLITE_BUSY`, which `EnableRetryOnFailure` retries.
- Errors are a `TursoException`, with the same codes in `SqliteCode`. `HranaException` is only for a server: catch `TursoException` in code that uses both.
- SQLite works on the thread that calls it, so the asynchronous methods complete before they return, also when they wait for another writer.
- `Regex.IsMatch` runs with the regular expressions of .NET. Turso Cloud uses PCRE2, which differs in a few details ([compatibility page](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md#querying)).
- The engine is plain SQLite. What libSQL adds needs a server. The [vector functions](#vectors) for 32-bit numbers are there, written in C#, and a search with a [vector index](#vector-indexes) reads every row instead. A file has no connection pool: every `Open` opens it again.
- `Streaming`, the HTTP settings and [tracing](#tracing) are about a server and have no effect. A file together with `Server` or `Token` is refused.

### Functions written in C#

On a local file the engine runs inside the application, so SQL and LINQ can call C# code. A server cannot: there these methods throw a `NotSupportedException`.

```csharp
connection.CreateFunction("initials", (string name) => string.Concat(name.Split(' ').Select(word => word[0])));
connection.CreateAggregate("longest", "", (string longest, string name) => name.Length > longest.Length ? name : longest);
connection.CreateCollation("BY_LENGTH", (x, y) => x.Length.CompareTo(y.Length)); // ORDER BY Name COLLATE BY_LENGTH
```

With EF Core add them to each connection it creates, and declare the function in the model:

```csharp
public class AddFunctions : DbConnectionInterceptor
{
    public override DbConnection ConnectionCreated(ConnectionCreatedEventData eventData, DbConnection result)
    {
        ((TursoConnection)result).CreateFunction("initials", (string name) => string.Concat(name.Split(' ').Select(word => word[0])));
        return result;
    }
}

options.UseTurso("Data Source=app.db").AddInterceptors(new AddFunctions());

// In the context
public static string Initials(string name) => throw new NotSupportedException("Only for LINQ.");

protected override void OnModelCreating(ModelBuilder modelBuilder)
    => modelBuilder.HasDbFunction(() => Initials(default!)).HasName("initials");

// In a query
context.People.Where(p => PeopleContext.Initials(p.Name) == "AL");
```

- A function belongs to its connection, open or closed, and is there again after a close and a reopen. Creating one with the same name replaces it; `null` instead of the function removes it.
- A function takes up to 8 arguments and an aggregate up to 4, or any number as `object?[]`. Values are converted as `GetFieldValue<T>` does. A NULL needs a type that accepts it, such as `long?`; a `string` gets `null`.
- What the code throws becomes a `TursoException`, with the original in `InnerException`, and nothing of that statement is saved. If it was a collation, an open transaction is rolled back too.
- The code runs on the thread of the query, and cannot use the connection that is calling it. A timeout does not interrupt it: it is checked when the code returns.
- The seed of an aggregate is shared by all the groups: use a value, not a list that the code changes.
- `isDeterministic: true` says that the same arguments always give the same result. SQLite needs it for an index on an expression. **An index or a table that uses a function or a collation of the application can only be written by a connection that has it**, so other tools will fail on it.
- On a Turso Database file, engine 0.8.3: a name has one function, not one for each number of arguments; the names of its own functions and collations are refused, because it would go on using its own; a collation works in queries, not in a table or an index; and the error of a function rolls an open transaction back.

### Turso Database

[Turso Database](https://docs.turso.tech) is the engine that Turso is writing in Rust. It reads and writes SQLite files, but it is neither SQLite nor libSQL, so it has a package of its own, `EfTurso.Database`. **Experimental:** the engine is young, and so is this package.

```csharp
options.UseTursoDatabase("Data Source=app.db");
```

With ADO.NET alone use `EfTurso.Database.Data`:

```csharp
await using var source = new TursoDatabaseDataSource("Data Source=app.db");
await using var connection = await source.OpenConnectionAsync();
```

LINQ, `SaveChanges`, migrations, `EnableRetryOnFailure` and `dotnet ef dbcontext scaffold` work as in `EfTurso`, and what is written for a [SQLite file](#local-sqlite-files) about `:memory:`, waiting writers, errors and asynchronous methods is true here too. The differences:

- `BeginImmediateTransaction` needs `using EfTurso.Database;`.
- The engine comes from the package `Turso.Data.Native` 0.8.3, for Windows, Linux and macOS, x64 and Arm64.
- A timeout or a cancellation stops a query between two rows. A write that has started always finishes.
- The engine keeps the names of the tables in lower case. Queries do not notice, but `scaffold` generates the classes from those names.
- Some SQL behaves differently from SQLite, in two cases **without an error**. LINQ queries are written so that this does not happen; SQL written by hand has to take care: see the [compatibility page](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md#turso-database).
- One application can use `EfTurso` and `EfTurso.Database` together. A connection created for one engine is refused by the provider of the other.
- On Turso Cloud this engine is an opt-in beta (`turso db create --tursodb`). `UseTursoDatabase("Server=turso://...;Token=...")` connects to such a database. The provider turns the foreign keys on there too, at the head of each request that can write, so it costs no round trip. On Turso Cloud that setting can make the next request to the database slow (at times about 600 ms instead of 40, measured in December 2026), so a request that only reads does not send it. For a libSQL database, which is what Turso Cloud creates by default, use `EfTurso`.

### Starting from an existing database

`dotnet ef dbcontext scaffold` generates the entities and the context from the tables of a Turso database. The project needs the packages `EfTurso` and `Microsoft.EntityFrameworkCore.Design`:

```shell
dotnet user-secrets init
dotnet user-secrets set ConnectionStrings:Turso "Server=https://<db>-<org>.turso.io;Token=<token>"
dotnet ef dbcontext scaffold Name=ConnectionStrings:Turso EfTurso --output-dir Models
```

- Give the connection string by name, as above. If you write it in the command, **the token ends up in the generated code**; `--no-onconfiguring` avoids that too. A name is read from the configuration of the application, so it needs a project with a host (ASP.NET Core or a worker).
- The result is the one of the Sqlite provider: tables, views, keys, foreign keys, indexes, defaults, collations and `AUTOINCREMENT`. The lock table of the migrations and the `libsql_` and `__turso_` tables are left out.
- To choose the CLR types, it reads up to 65,537 rows of each table, which count as rows read in your Turso plan. Use `--table` to limit it.
- A [vector index](#vector-indexes) of libSQL becomes `IsVectorIndex(...)`. Any other index on an expression cannot be scaffolded, nor can a vector index with a filter or an option that `IsVectorIndex` does not have: the command stops and names it. Scaffold the other tables with `--table`.

### Migration lock

`Database.Migrate()` takes a lock row in `__EFMigrationsLock` so two migrators never run at once. A lock that has not been touched for 5 minutes is assumed to belong to a migrator that crashed and is taken over, and its age is measured with the server clock. The lock is not renewed while a migration runs (measured on Turso Cloud, #95: a write from a second connection waits for an open write transaction, so a heartbeat on a second connection could not renew it; the timeout is the only protection), so if one of your migrations can take longer than 5 minutes (a backfill, an index on a large table), raise it with `MigrationsLockTimeout`, otherwise a second migrator would take the lock and run in parallel with the first. A single statement that takes longer than the command timeout (100 seconds by default) also needs a longer `CommandTimeout`.

A migrator that cannot get the lock gives up after 15 minutes with a `TimeoutException` (it used to retry for ever). The message says what holds the lock and how to release it by deleting the row of `__EFMigrationsLock`. Change the limit with `MigrationsLockWaitTimeout` (`Timeout.InfiniteTimeSpan` waits for ever); to outwait a crashed migrator, keep it longer than `MigrationsLockTimeout`:

```csharp
options.UseTurso(connectionString, o => o
    .MigrationsLockTimeout(TimeSpan.FromMinutes(30))
    .MigrationsLockWaitTimeout(TimeSpan.FromMinutes(45)));
```

### Retries on transient failures

Retries are **off by default**. Turn them on with `UseTurso(..., o => o.EnableRetryOnFailure())`: up to 6 retries with exponential backoff, at most 30 seconds between two attempts. `EnableRetryOnFailure(maxRetryCount)` and `EnableRetryOnFailure(maxRetryCount, maxRetryDelay)` change the limits; leave the call out to disable retries. When the server answers 429 or 503 with a `Retry-After` header, the strategy waits at least that long (never more than the maximum delay).

| Retried (transient) | Never retried |
| --- | --- |
| Network failures: DNS, connection refused or reset, TLS (`HttpRequestException`, `SocketException`) | SQL errors: syntax, constraint violations, missing tables (`HranaException` without an HTTP status) |
| Timeouts (`TimeoutException`, the command timeout, the connect timeout) | Authentication and request errors: HTTP 400, 401, 403, 404 |
| HTTP 408, 425, 429 and 5xx | Cancellation by your token or `DbCommand.Cancel()` (`OperationCanceledException`) |
| A transaction that Turso Cloud rolled back because it was idle for too long | |
| A transaction refused because another connection writes (`SQLITE_BUSY`, see [Transactions that read and then write](#transactions-that-read-and-then-write)) | |

Each retry starts on a fresh server stream. EF retries the **whole unit of work**, so a transaction you open yourself has to go inside the strategy, as with any EF provider; the failed attempt's transaction is never committed, so its writes are not kept:

```csharp
var strategy = db.Database.CreateExecutionStrategy();
await strategy.ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync();
    // ... reads and writes ...
    await tx.CommitAsync();
});
```

**Seeding and retries.** `Migrate()` / `MigrateAsync()` run the `UseSeeding` / `UseAsyncSeeding` delegates inside the retry strategy, so after a transient failure the delegate runs again on the same context, which still tracks the entities of the failed attempt. That attempt can then fail with `DbUpdateException` or write a row twice, even if it checks first whether the row is there. Start the delegate with `context.ChangeTracker.Clear()`:

```csharp
options.UseSeeding((context, _) =>
{
    context.ChangeTracker.Clear();
    if (!context.Set<Blog>().Any(b => b.Name == "default"))
    {
        context.Add(new Blog { Name = "default" });
        context.SaveChanges();
    }
});
```

With retries on, `EnsureCreated()` / `EnsureCreatedAsync()` with a seeding delegate throws `InvalidOperationException`, because EF Core 10 opens its transaction outside the strategy. Run it inside the strategy, `db.Database.CreateExecutionStrategy().Execute(() => db.Database.EnsureCreated())`, and keep the `Clear()` above.

One risk remains: if a timeout or a lost connection hits the `COMMIT` itself, the server may have committed already, and running the unit of work again can duplicate a non-idempotent write. Make such writes idempotent (a unique key, `INSERT OR IGNORE`, an upsert) when you enable retries.

Connection string keys that tune the connection (all optional): `ConnectTimeout` (seconds to open a connection, default no limit of its own), `ConnectionLifetime` (seconds a pooled connection is reused, default 120, `0` = for ever), `Streaming` (default `false`, see [Reading large results](#reading-large-results)) and `MaxResponseSize` (bytes, default 64 MiB; it limits the decompressed size). Responses are compressed when the server supports it: Turso Cloud uses gzip. There is nothing to configure. Commands have their own limit, see the next section.

### Reading large results

By default a query is read whole before its first row is available. That is the right choice for almost every query. For a large export or report, add `Streaming=true` to the connection string:

```csharp
options.UseTurso("Server=https://<db>-<org>.turso.io;Token=<token>;Streaming=true");

await foreach (var order in db.Orders.AsNoTracking().AsAsyncEnumerable())
{
    // the rows arrive while you read them
}
```

The memory used no longer grows with the result, the first row arrives sooner, and `MaxResponseSize` limits one row instead of the whole result.

- **Read the rows without long pauses.** Turso Cloud interrupts a result that nobody reads for about 10 seconds or more. The total time does not matter: a query read slowly for over a minute completed. When it happens the reader throws a `HranaException`, and it never passes the rows read so far for the whole result. Do not wait for a user or a slow service inside the loop.
- It has no effect inside a transaction, nor on commands that are not a `SELECT`: they are read whole, as always.
- It gives no benefit with `ToList()`, which keeps all the rows anyway, or with `EnableRetryOnFailure()`, because EF Core then reads the whole result first to be able to retry.
- `CommandTimeout` limits each wait for the server, not the whole reading.
- Each query sends one more small request, to close its stream on the server. Nobody waits for it.
- To use it for some queries only, give those a `DbContext` (or a `TursoConnection`) with a connection string of its own.

### Saving many rows

`SaveChanges` sends up to **500 rows in one request**. When they are all the rows of the save, the transaction is in the same request, `COMMIT` included (#275): the server checks that each statement changed its row, and commits or rolls back by itself. With more rows, or with new rows that need the generated key of other new rows, there is one request for each group and one for the `COMMIT`. Inserting 1,000 rows on Turso Cloud took about 0.25 seconds instead of 40 (#143). A single row is one request without a transaction, as before.

- A save in one request has no transaction on the client, like the save of a single row: the log shows no `BEGIN` and `COMMIT`. If a row was changed or deleted by somebody else, nothing is saved and the provider runs the save again with a transaction, so you get the same `DbUpdateConcurrencyException` as always, two requests later.
- These saves keep the transaction of EF Core and a separate `COMMIT`: inside a transaction of yours, with a transaction or command interceptor, with `EnableRetryOnFailure` (see [the risk of a lost answer](#one-request-and-retries)), on a table with `UseSqlReturningClause(false)`, and with `context.Database.AutoTransactionBehavior = AutoTransactionBehavior.Always`, which is how you turn the single request off.
- <a id="one-request-and-retries"></a>If the answer is lost, because of a timeout or of the network, a save in one request may have been committed or not: look at the data before you save again. This is why `EnableRetryOnFailure`, which saves again by itself, turns the single request off: with a separate `COMMIT` a lost answer to the rows means that nothing was saved.
- `UseTurso(..., o => o.MaxBatchSize(n))` changes the number of rows per request; `MaxBatchSize(1)` sends one at a time. More than 500 gained nothing when measured.
- A request is also closed when its values reach 4 MiB, so rows with large texts or BLOBs travel in smaller groups.
- The command timeout applies to each request, so to all the rows in it.
- If a row violates a constraint, `DbUpdateException.Entries` holds the entity of that row. Nothing of that `SaveChanges` is kept.
- All the rows of a request run before EF Core checks for concurrency conflicts. So if one row has a conflict and a later one violates a constraint, you get the `DbUpdateException` of the constraint, not a `DbUpdateConcurrencyException`. With `AutoTransactionBehavior.Never` the rows after the conflict stay saved.
- For EF Core a request is one `DbCommand`: it is logged once, and a command interceptor sees it once. An interceptor that replaces the command with one of another type needs `MaxBatchSize(1)`.

### Using your own HttpClient

By default the provider keeps one `HttpClient` per server. To add resilience handlers, logging, metrics, a proxy or custom certificates with the tools you already use, or to put a fake handler under the provider in your own tests, give it an `HttpClient`:

```csharp
// with IHttpClientFactory (a named or typed client with your handlers)
services.AddHttpClient("turso").AddStandardResilienceHandler();
services.AddDbContext<AppDbContext>((sp, o) => o.UseTurso(connectionString,
    t => t.UseHttpClient(() => sp.GetRequiredService<IHttpClientFactory>().CreateClient("turso"))));

// or a fixed client
options.UseTurso(connectionString, t => t.UseHttpClient(myHttpClient));

// direct ADO.NET
var connection = new TursoConnection(connectionString, myHttpClient); // or connection.HttpClient = ... while closed
```

Rules:
- The client is **yours**: the provider never disposes it and never changes its handler, base address or `Timeout`. The requests go to the `Server` of the connection string with an absolute URI, so the client needs no `BaseAddress`.
- Set the client's `Timeout` longer than your command timeouts (`HttpClient` defaults to 100 seconds), or it ends a long command before the provider's own timeout does.
- Still applied: the token (sent with every request), `MaxResponseSize`, the command timeout, cancellation and the `https` rule (`http` only for loopback).
- No longer applied: `ConnectionLifetime` and `ConnectTimeout`, because they belong to the handler. Configure them on your `SocketsHttpHandler` (`PooledConnectionLifetime`, `ConnectTimeout`).
- Compressed responses are up to your handler too: they are off unless you set `AutomaticDecompression = DecompressionMethods.All` on it. Large results are then several times smaller on the network.
- Retries: a resilience handler and `EnableRetryOnFailure` both retry. Use one of them, or keep the handler's retries off for the requests that write: a handler that resends a request cannot know which statements are safe to repeat.

### Tracing

The provider emits a span for each request it sends to the server, with the standard tracing API of .NET (`ActivitySource`), so OpenTelemetry, Application Insights and similar tools can show it. Add the source `EfTurso`:

```csharp
services.AddOpenTelemetry().WithTracing(t => t
    .AddSource("EfTurso")
    .AddHttpClientInstrumentation()); // optional: the HTTP span under each request
```

The spans add what the HTTP span cannot say, because every request is a `POST` to the same address and an error of a statement can arrive with HTTP 200:

| | |
|---|---|
| Name | `turso execute`, `turso batch` (`SaveChanges` with several rows, `TursoBatch`), `turso sequence` (scripts), `turso describe`, `turso cursor` (`Streaming=true`) or `turso close` |
| `db.system.name` | `turso` |
| `turso.request.kind` | The second word of the name |
| `db.operation.batch.size` | The number of statements, when there are at least two |
| `db.response.status_code` | The error code of the server for a statement, such as `SQLITE_CONSTRAINT` |
| `error.type` | That code, or the HTTP status, or the type of the exception. The status of the span is then `Error` |

- **Never recorded:** the SQL text, the values of the parameters, the token and the messages of the errors, which can contain some of them. The HTTP span of .NET records the address of the server.
- A `turso cursor` span lasts until the reader ends, so it includes the time your code takes to read the rows.
- A script run with `ExecuteNonQuery` gives two spans, and the first one is marked as failed: it is the first attempt, which the server refuses because the text has several statements.
- When nothing listens to the source, no span is created.

### Command timeout and cancellation

Every command times out after 100 seconds by default, as the fixed HTTP timeout used to. Set another limit with `UseTurso(..., o => o.CommandTimeout(seconds))` or `command.CommandTimeout`, or with `Default Timeout` in the connection string for all the commands that do not have one; `0` means no limit. A command that runs out of time throws a `TimeoutException`, which the retrying execution strategy treats as transient. Cancelling a token or calling `DbCommand.Cancel()` throws an `OperationCanceledException`, which is never retried. Hrana over HTTP cannot interrupt a statement the server is already running: the client stops waiting, and the server finishes or aborts the statement by itself.

### Synchronous and asynchronous calls

Prefer the async methods (`ExecuteReaderAsync`, `SaveChangesAsync`, ...) in web and other server code: a request to Turso is a network round trip, and an async call frees the thread while it waits. The synchronous methods work and send a real synchronous HTTP request, so they do not block a thread-pool thread on a hidden async operation or deadlock under a `SynchronizationContext`, but the calling thread is still held for the whole round trip. If you give the provider your own `HttpClient`, the synchronous methods wait on the async path instead, because your handlers may not support synchronous sends.

### Transactions and savepoints

A transaction runs on one Hrana stream; a command on a connection with a pending transaction must have it assigned (`command.Transaction`), which EF Core does for you. Committing or rolling back twice throws an `InvalidOperationException`. Savepoints are supported (`Save`, `Rollback(name)`, `Release`), so EF Core can make `SaveChanges` inside your own transaction recoverable. Disposing a transaction that was not completed rolls it back, waiting at most 5 seconds; if the server cannot be reached the stream is simply abandoned and the server discards the transaction.

The `COMMIT` and the `ROLLBACK` close the stream in the same request, so the end of a transaction costs one round trip and closing the connection after it costs none. For this reason a `COMMIT` that the server refuses, for example because of a foreign key declared `DEFERRABLE INITIALLY DEFERRED`, ends the transaction: nothing of it is saved, `Rollback` and `Dispose` work without a request, and calling `Commit` again throws an `InvalidOperationException`. Run the transaction again from the start. On a local file a refused `COMMIT` leaves the transaction open, as SQLite does.

If the server closes the stream while the transaction is open, the transaction is lost. The statement that finds out throws a `HranaException`, and the following ones, `Commit` included, throw an `InvalidOperationException` instead of running outside the transaction. Roll back or dispose the transaction (no request is sent), then run it again from the start. `TursoRetryingExecutionStrategy` does not retry this error, except when the server says that the transaction was idle for too long (below).

The provider also asks the server, at the end of every request of a transaction, whether the transaction is still open. The question travels in the same HTTP call, so it costs no round trip. If the transaction is gone although the stream is alive, the provider stops in the same way. This happens, for example, when an `INSERT OR ROLLBACK` finds a conflict: SQLite rolls back the whole transaction, not only the statement, and you get the error of the conflict. If no statement failed, the `HranaException` says that the server no longer has the transaction open. The check comes after the statements, so those of that request may have been saved outside the transaction: check the data before you run them again. Do not end a transaction with SQL text such as `END` or `COMMIT TRANSACTION`: use `Commit` and `Rollback`.

A server can ask for the next requests of a transaction to go to another address (the `base_url` of Hrana), for example to keep it on one instance behind a load balancer. The provider follows it until the stream is closed, and sends the token there too, with the same rules as for `Server`: `https` only, plain `http` only for loopback hosts and only if the connection uses `http` as well. An address that breaks them stops the transaction with a `HranaException`.

**Limits of Turso Cloud on a transaction.** The [Turso reference](https://docs.turso.tech/sdk/http/reference) gives two. This is what they do in practice, measured on one Turso Cloud database in December 2026 (#162):

- **10 seconds without a request.** A pause of 9 seconds between two statements was fine; after 11 seconds the transaction had been rolled back. The next statement, or the `COMMIT`, throws a `HranaException` (`SQLITE_BUSY`, "the stream was idle for too long", or HTTP 404, "stream not found", after a longer pause) and nothing of the transaction is kept. Its `IsTransient` is `true`, so with `EnableRetryOnFailure` a transaction that runs inside the execution strategy starts again; one that always pauses for too long fails every time, until the retries run out. Do no slow work (calls to other services, long computations, waiting for a user) between the statements of a transaction. The time a statement takes does not count: single statements of 12 to 28 seconds, a `CREATE INDEX` included, completed.
- **5 seconds for the whole transaction.** It was not enforced: transactions of up to 60 seconds committed, and so did one of 45 seconds while another connection was waiting to write. Do not rely on it, because Turso documents the limit and the other writers wait the whole time. Split large data migrations.

#### Transactions that read and then write

A transaction takes the write lock at its **first write**, so many of them can read at the same time. If it reads, another connection writes, and then it writes too, the server refuses that write at once: `HranaException` with `HranaCode` `SQLITE_BUSY`, "database is locked" (inside a `DbUpdateException` when it comes from `SaveChanges`). This protects your data: what the transaction read may no longer be true. Repeating only the statement does not help, because the whole transaction has to run again. There are two ways to handle it:

- **Run it again**, when conflicts are rare. With `EnableRetryOnFailure` put the transaction inside the execution strategy, as shown in [Retries on transient failures](#retries-on-transient-failures): it starts again and reads the new values. Begin with `context.ChangeTracker.Clear()`, or EF Core keeps the values of the first attempt. Without the strategy catch the exception, roll back and start again yourself.
- **Take the lock first**, for a short transaction that must not fail this way:

  ```csharp
  await using var tx = await db.Database.BeginImmediateTransactionAsync(); // BEGIN IMMEDIATE
  var item = await db.Stock.SingleAsync(s => s.Id == id);
  item.Quantity -= 1;
  await db.SaveChangesAsync();
  await tx.CommitAsync();
  ```

  The other writers, and the other transactions of this kind, wait until it ends; reads outside such transactions do not. It costs one request more. In ADO.NET it is `connection.BeginImmediateTransaction()`.

  Keep it short, because the server does not refuse who waits (measured in December 2026):

  | | Turso Cloud | Local `sqld` |
  | --- | --- | --- |
  | The transaction that holds the lock keeps sending requests | The others wait until it ends: 3 minutes in the longest test | After 5 seconds of somebody waiting it is cancelled (`TRANSACTION_TIMEOUT`) |
  | It sends nothing | It is rolled back after 10 seconds | The same 5 seconds |

  On Turso Cloud the wait is therefore limited by the client: the command timeout, or 100 seconds for `BeginImmediateTransaction`, then `TimeoutException`.

`SaveChanges` without a transaction of your own is not affected, because it does not read first.

#### When the transaction starts

`BeginTransaction` sends nothing: the `BEGIN` goes to the server at the head of the first request of the transaction, in the same HTTP call, which saves one round trip per transaction. A transaction in which no statement runs costs no request at all, neither to begin nor to commit, roll back or dispose. The consequence is that a problem with the server (unreachable, wrong token) is reported by the first statement and not by `BeginTransaction`. On Turso Cloud a transaction with one `INSERT` took about 1.9 round trips instead of 2.6 (measured by the `#43 benchmark` of the cloud gate). The `COMMIT` still needs its own request: when it is sent the provider cannot know that it follows the last statement, and holding the last statement back to send the two together would delay its result and its error.

### Using the ADO.NET provider directly

The types and members have the shape of `Microsoft.Data.Sqlite`:

```csharp
await using var connection = new TursoConnection(connectionString);
await connection.OpenAsync();

await using var command = new TursoCommand("SELECT Name FROM Blogs WHERE Id = @id", connection);
command.Parameters.Add(new TursoParameter("@id", 1));
await using var reader = await command.ExecuteReaderAsync();
```

- `CreateCommand`, `BeginTransaction`, `ExecuteReader`, `Parameters` and their asynchronous versions return the types of the provider, so there is nothing to cast. `TursoCommand.Transaction` only accepts a `TursoTransaction`.
- **`DbType` and `Size` of a parameter have no effect.** A value is stored according to its .NET type (see the [types table](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md#types)), and never cut to `Size`, while `Microsoft.Data.Sqlite` cuts it. To store another type, convert the value.
- C# takes a constant zero for an enum, so `new TursoParameter("@n", 0L)` calls the constructor with a `DbType`. It throws an `ArgumentException` instead of storing NULL. Write `0`, `(object)0L` or `AddWithValue("@n", 0L)`; variables are not affected.
- **`Open()` does not contact the server.** Hrana is plain HTTP, so a wrong URL, a bad token or a network failure only appear when the first command runs. `Open()` only validates the connection string. To check reachability and credentials up front, run `SELECT 1` or read `ServerVersion` (the server's `sqlite_version()`, asked once per open connection).
- `ConnectionString` cannot change while the connection is open, and `StateChange` is raised on open and close.
- In asynchronous code close with `await using`, `CloseAsync` or `DisposeAsync`. If a transaction was left open, closing asks the server to drop it and waits up to 2 seconds for the answer: the asynchronous methods await it, `Close` and `Dispose` block the thread.
- Transactions are always `Serializable` (that is what SQLite gives); any defined `IsolationLevel` is accepted and reported as such, `Chaos` and undefined values throw.
- `TursoBatch` (`connection.CreateBatch()`) sends several statements in **one request** and stops at the first failure (the statements before it have run, the ones after it have not; the exception names the failed one). A statement that does not parse fails the batch too, but whether the statements before it ran depends on the server (a local sqld rejects the whole batch first, Turso Cloud runs the earlier ones): use a transaction when that matters. `ExecuteReader` returns one result set per statement that returns columns. It is not atomic outside a transaction, and `Timeout` / `Cancel()` apply to the batch as a whole.
- `ExecuteNonQuery` runs a **script** (a text with several statements), and so does `ExecuteSqlRaw` in EF Core: for example the output of `dotnet ef migrations script`. The command must have no parameters, and the result is `-1` because the server does not report the number of rows. A script stops at the first failure and what ran before stays saved, unless it runs in a transaction or has its own `BEGIN` and `COMMIT`. It costs one more round trip than a single statement: the command is first sent as usual, and again as a script when the server answers that it has several statements. With parameters use a `TursoBatch`; `ExecuteReader` and `ExecuteScalar` still accept one statement only.
- `ExecuteReader(CommandBehavior.SchemaOnly)` does **not run** the statement: the server only parses it, and the reader has the columns and no rows. A `TursoBatch` refuses it with a `NotSupportedException`. `GetColumnSchema`, `GetSchemaTable` and `DataTable.Load` work too. The server does not say which table a column comes from, so keys and nullability are unknown and `CommandBehavior.KeyInfo` has no effect. A column whose values have different types is described as `object`.
- `GetSchema` and `GetSchemaAsync` describe the database, each collection with **one request**: `connection.GetSchema("Columns", ["Blogs"])` returns a `DataTable` with the columns of one table.

  | Collection | Restrictions | A row for each |
  | --- | --- | --- |
  | `MetaDataCollections`, `ReservedWords` | None | Collection of this table, word. They need no open connection. |
  | `Tables` | Name, type (`table` or `view`) | Table or view |
  | `Columns` | Table, column | Column of a table or view |
  | `Indexes` | Table, name | Index, those of a `PRIMARY KEY` or `UNIQUE` included |
  | `IndexColumns` | Table, index, column | Column of an index. The name is NULL for an expression. |
  | `ForeignKeys` | Table, name | Column of a foreign key |

  Restrictions ignore the case, and `null` stands for any value. `ORDINAL_POSITION` starts from 1. The tables of the engine are left out (`sqlite_`, `libsql_`, `__turso_`, and the one behind each vector index); those of the EF Core migrations are not. The engine does not say the name of a foreign key, so `CONSTRAINT_NAME` is made of the table and a number. On libSQL and SQLite, `Columns` fails with "no such table" when a view reads a table that does not exist any more: drop the view, or ask for one table. On a local Turso Database file (engine 0.8.3) the names of the tables are in lower case, because the engine keeps them so, `DATA_TYPE` has no length (`VARCHAR` for `VARCHAR(50)`), and all collections but `Tables` fail with a syntax error when the name of a table contains a `"`.
- Parameters are bound **by name**: `:name`, `@name` or `$name` in the SQL, and the `ParameterName` may carry one of those prefixes (only one is removed). A parameter without a name (a positional `?`) throws an `InvalidOperationException` before anything is sent, and `TursoCommand.Connection` only accepts a `TursoConnection`.
- `System.Half` values can be parameters and are read with `GetFieldValue<Half>`. They are stored as `REAL`, like `float`. For entity properties see the [types table](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md#types).
- `TursoFactory.Instance` is the `DbProviderFactory`. Its connections reach a server; for a local file use `TursoSqliteDataSource`. To resolve it by name: `DbProviderFactories.RegisterFactory("EfTurso.Client", TursoFactory.Instance);`

#### Trimming and NativeAOT

`EfTurso.Client`, `EfTurso.Data` and `EfTurso.Database.Data` can be used in applications published with `PublishTrimmed` or `PublishAot`: the packages declare it, the build checks it, and the CI runs a native executable against `sqld` and on a file. This is only about the ADO.NET layer. With EF Core (the `EfTurso` package) it is not supported, because EF Core itself does not fully support NativeAOT.

### Checking the database

`Database.CanConnect()` (and `CanConnectAsync()`) runs `SELECT 1`, so it is `true` only when the server is reachable and accepts the token. `EnsureCreated()` first checks the same way: a wrong token or an unreachable server fails right there with the real cause. A Turso database is created in the dashboard or CLI, so the provider never creates or deletes one (`Delete` throws `NotSupportedException`); `EnsureCreated` only creates the tables, and only when the database has none yet. With a [local file](#local-sqlite-files) `CanConnect()` is `false` until the file exists, `EnsureCreated` creates it and `EnsureDeleted` deletes it.

### Vectors

A `float[]` property with the column type `F32_BLOB(n)`, where `n` is the number of values, is stored as a vector. LINQ can order and filter by the distance between two of them, for example to find the texts closest to a question:

```csharp
modelBuilder.Entity<Document>().Property(d => d.Embedding).HasColumnType("F32_BLOB(1536)");

float[] question = await GetEmbeddingAsync("How do I reset my password?"); // from your embedding model
var nearest = await context.Documents
    .OrderBy(d => EF.Functions.VectorDistanceCosine(d.Embedding, question))
    .Take(5)
    .ToListAsync();
```

| Method | SQL | libSQL | Turso Database | SQLite file |
| --- | --- | --- | --- | --- |
| `VectorDistanceCosine` | `vector_distance_cos` | Yes | Yes | Yes |
| `VectorDistanceL2` | `vector_distance_l2` | Yes | Yes | Yes |
| `VectorDistanceDot` | `vector_distance_dot` | No | Yes, only in the package `EfTurso.Database` | No |

- With `UseTursoDatabase` the methods need `using EfTurso.Database;`.
- A vector with the wrong number of values is refused before it is sent. The engines do not check it when a row is written, and a search would then fail for every row.
- The distance to a `null` vector is NULL, which comes first in the order: add `Where(d => d.Embedding != null)`.
- The query reads every row. On libSQL a [vector index](#vector-indexes) avoids it.
- A subquery cannot order by a distance from a column of the outer query (`no such column`): SQLite has this limit for every expression. Use a join.
- On a SQLite file the functions are written in C#, with the bytes and the results of libSQL, so that tests need no server and the vectors can move between the two. SQL written by hand has `vector`, `vector32`, `vector_extract`, `vector_distance_cos` and `vector_distance_l2`, only for vectors of 32-bit numbers. They exist only in connections of this provider: another program that opens the file does not have them.
- Adding a required vector column to a table that exists: `dotnet ef migrations add` writes an empty vector as the default value, which is refused when the migration runs. Put a vector of the right length there, or make the property nullable.
- Without the column type a `float[]` is a JSON text, as in the Sqlite provider. The methods work on it too, but it is larger and nothing checks its length.

### Vector indexes

On libSQL a vector index finds the closest rows without reading the whole table. Declare it in the model, let a migration create it, and search with `VectorSearch`:

```csharp
modelBuilder.Entity<Document>().HasIndex(d => d.Embedding).IsVectorIndex(VectorMetric.Cosine);

var nearest = await context.Documents
    .VectorSearch(d => d.Embedding, question, 5) // the 5 closest rows, the closest first
    .Include(d => d.Author)
    .ToListAsync();
```

**It makes searches cheap and writes expensive.** The index is a graph: to add a row, libSQL first searches its neighbors and then changes them too. Turso counts these rows. Measured on a local `sqld` 0.24.32 with 1,000 made-up rows:

| | Rows read | Rows written | Time |
| --- | --- | --- | --- |
| Insert a row, without the index | 1 | 1 | 0.5 ms |
| Insert a row, vectors of 384 values | 70 | 25 on average, 41 for the last ones | 11 ms |
| Insert a row, vectors of 1,536 values | | | about 75 ms |
| Search 10 rows with the index, 384 values | 210 | | |

It is worth it for a large table that is searched often and changes little. For a small one `OrderBy` with `VectorDistanceCosine` is enough. For the same reason, creating the index on a table that already has many rows takes long: raise `CommandTimeout` for that migration, or create it when the table is still empty.

- The index is **approximate**: it can miss a close row. In a test with 1,500 rows it found all of the 10 closest ones, and about 9 of 10 after 200 vectors had been changed with `UPDATE`. In a table of a few rows, it can miss one that is written after a delete. `REINDEX <index>` builds it again.
- `VectorSearch` is a method of the `DbSet`, for the start of a query. What follows, a query filter of the model included, works on the rows already found: `.VectorSearch(..., 5).Where(...)` can give fewer than 5. Ask for more rows, then use `Take`. Rows with a `null` vector are not found.
- `IsVectorIndex` also takes `maxNeighbors` and `compressNeighbors`, which make the index smaller. Measure the results first: with 20 neighbors and vectors of 384 values, the test above found 4 rows of 10.
- An index that libSQL cannot have is refused when the model is built: unique, with a filter, on more than one property, on a column that is not `F32_BLOB(n)`, or with a space or a hyphen in its name. A unique one would crash the server at the first row, and so would a search for 0 rows.
- A **SQLite file** has no vector index. Migrations leave it out and `VectorSearch` reads every row, with exact results, so that tests need no server. A script for the server must come from a context that is connected to the server.
- **Turso Database** has no vector index either: `EfTurso.Database` has no `IsVectorIndex`, and refuses a model that has one.

### Decimal precision

SQLite has no decimal type, so `decimal` values are stored as TEXT (exact), in one form for each number: `10m` and `10.00m` are both `10.0`. The first beta kept the zeros of C#, so `==` could miss rows: the [changelog](https://github.com/GCaringi/EfTurso/blob/master/CHANGELOG.md) has the SQL that converts existing values. A value read from the database has no zeros at the end: format it when you show it.

The server cannot do decimal arithmetic. Arithmetic, comparisons, `OrderBy`, `%` and the aggregates `Sum`, `Average`, `Min` and `Max` over `decimal` are evaluated in the database as IEEE-754 doubles (`CAST(x AS REAL)`), which hold about 15 significant digits; the result is read back as a `decimal` with 15 significant digits, on .NET 10 and on .NET 11 alike. Values with more digits are stored and read back exactly, but a query that computes with them can lose the trailing digits. Keep `decimal` properties to 15 significant digits or fewer if you compute with them in queries.

Equality (`==`, `!=`) between a decimal arithmetic result and a decimal value (constant, parameter or column) is evaluated on doubles too: the other side is cast to REAL. Because it compares doubles, an exact match can still fail on a result that is not exactly representable (for example `a / 3m == 0.3333333333333333m`); compare with a range (`>=` / `<=`) when you need tolerance.

**Exact decimals on a local file.** With this option queries compute decimals in C#, with up to 28 digits, on a file of SQLite or of Turso Database:

```csharp
options.UseTurso("Data Source=app.db", o => o.UseExactDecimals());
```

It covers arithmetic, `%`, comparisons, `OrderBy`, `Sum`, `Average`, `Min` and `Max`. It is off by default, for these reasons:

- **A server cannot do it.** Opening the connection throws a `NotSupportedException`. If you test on a file and run on a server, leave the option off, or the same query can give other digits.
- A query is slower, because the engine calls C# for each row.
- A result too large for a `decimal` is an error, as in C#, not an approximate number. On a Turso Database file it also rolls an open transaction back. A division by zero is NULL, with the option and without.

The option is for the SQL of EF Core. The SQL that you write by hand stays as it is: `SUM("Price")` still adds doubles.

## Requirements

- .NET 10
- Entity Framework Core 10 (`10.0.x`). This is the only supported EF Core major version for now; the provider relies on EF Core Sqlite internals, so the dependency is limited to the range `[10.0.10, 10.1.0)` and a weekly CI job checks it against the latest 10.0.x patch.
- All the `EfTurso` packages at the same version. Installing `EfTurso` or `EfTurso.Database` brings the right version of the others; if your project also references one of them directly, update them together. NuGet refuses an older one (`NU1605`) but only warns about a newer one (`NU1608`): do not ignore that warning, the combination can fail at runtime.
- Coming from `10.0.1-beta` or earlier: what was in `EfTurso.Data` is now in `EfTurso.Client`, and `EfTurso.Data` is the package for [local files](#local-sqlite-files). Replace `using EfTurso.Data;` with `using EfTurso.Client;`, and a direct reference to `EfTurso.Data` with `EfTurso.Client` if you only use a server. Code that only calls `UseTurso` does not change.
- A [Turso Cloud](https://turso.tech) database and its auth token, or nothing for a [local file](#local-sqlite-files)

> **Transport:** the server URL must use `https` (a `libsql://` or `turso://` URL is rewritten to `https://`). Plain `http` is accepted only for loopback hosts such as a local `sqld` (`http://localhost:8080`), so the auth token is never sent in clear text. Other schemes, malformed URLs and URLs with user info throw `ArgumentException`.

> **Errors:** server and HTTP failures are thrown as `HranaException`, which derives from `System.Data.Common.DbException`, so `catch (DbException)` works. Its base type is `TursoException`, the error of a database wherever it is, with the same code in `SqliteCode`. `HranaCode` holds the error code the server returned for a failed statement (for example `SQLITE_CONSTRAINT`), `StatusCode` the HTTP status of an HTTP-level failure, and `IsTransient` says whether running the operation again can help. It is `true` for the statuses 408, 425, 429 and 5xx, for a transaction that the server rolled back because it was idle or refused because another connection writes (`SQLITE_BUSY`), and for a `Streaming=true` result that was interrupted. A transaction has to run again from the start. A truncated or malformed server response is also reported as a `HranaException`, never as a parsing exception.

> **Tests:** the test suite runs against a local `sqld` container (no account needed) and on local files, SQLite and Turso Database, on Linux and Windows, on every pull request, and a release is also verified against a real Turso Cloud database before it is published. How to run each tier is in [CONTRIBUTING.md](https://github.com/GCaringi/EfTurso/blob/master/CONTRIBUTING.md#running-the-tests).

## Architecture

This provider takes advantage of the ~99% SQL compatibility between libSQL and SQLite. Instead of reinventing LINQ translation, type mapping and migrations SQL generation, it **inherits** those layers from `Microsoft.EntityFrameworkCore.Sqlite`, replaces the **connection/protocol layer** with the Hrana protocol over HTTP, and adapts the few parts that a remote server needs.

| Layer | Source |
|---|---|
| LINQ → SQL translation | Inherited from Sqlite; the `ef_*` functions are rewritten to plain SQL |
| Type mapping | Inherited from Sqlite |
| SQL generation & migrations | Inherited from Sqlite; own migration lock |
| `SaveChanges` batching, retries, scaffolding | `EfTurso` |
| Connection / protocol | `EfTurso.Client` (Hrana over HTTP) |
| Local files | `EfTurso.Data` (SQLite inside the process), `EfTurso.Database.Data` (Turso Database) |
| EF Core integration (`UseTurso`, options) | `EfTurso`; `EfTurso.Database` compiles the same files for its engine |

## Project Structure

```text
/src
  EfTurso.Client/                      # ADO.NET layer (System.Data.Common), for servers
  EfTurso.Data/                        # the same ADO.NET layer on local SQLite files
  EfTurso/                             # EF Core provider
  EfTurso.Database.Data/               # the same ADO.NET layer on local Turso Database files
  EfTurso.Database/                    # EF Core provider for Turso Database
/test
  EfTurso.Client.Tests/
  EfTurso.Data.Tests/
  EfTurso.Tests/
  EfTurso.FunctionalTests/
  EfTurso.Database.Tests/
  EfTurso.Database.Provider.Tests/     # EfTurso.Tests, compiled for EfTurso.Database
  EfTurso.Database.FunctionalTests/    # EfTurso.FunctionalTests, compiled for EfTurso.Database
  EfTurso.AotSmokeTest/                # NativeAOT executable that uses the ADO.NET packages
```

## Resources

- [Turso Documentation](https://docs.turso.tech)
- [Hrana Protocol Specification](https://github.com/tursodatabase/libsql/blob/main/docs/HRANA_3_SPEC.md)

## Contributing

Issues and pull requests are welcome. Please read [CONTRIBUTING.md](https://github.com/GCaringi/EfTurso/blob/master/CONTRIBUTING.md) first: it covers the technical scope, the branch flow and the contribution workflow. Please follow the [Code of Conduct](https://github.com/GCaringi/EfTurso/blob/master/CODE_OF_CONDUCT.md). To report a security problem, use the private channel in [SECURITY.md](https://github.com/GCaringi/EfTurso/blob/master/SECURITY.md), not a public issue.

## License

MIT. See [LICENSE](https://github.com/GCaringi/EfTurso/blob/master/LICENSE).
