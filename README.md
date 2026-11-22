<div align="center">

<img src="assets/icon_final_512.png" alt="EfTurso" width="96" />

# EfTurso

**Entity Framework Core 10 provider for [Turso](https://turso.tech) / libSQL. Write LINQ, not HTTP.**

[![NuGet Version](https://img.shields.io/nuget/v/EfTurso?label=NuGet&color=512BD4)](https://www.nuget.org/packages/EfTurso/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/EfTurso?label=Downloads&color=success)](https://www.nuget.org/packages/EfTurso/)
[![CI](https://github.com/GCaringi/EfTurso/actions/workflows/ci.yml/badge.svg)](https://github.com/GCaringi/EfTurso/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

Keep using `DbContext`, `Include`, `Where` and migrations exactly as you know them.
Under the hood, the provider talks to Turso Cloud over the [Hrana protocol](https://docs.turso.tech/reference/hrana).

> **Alpha:** this is an early alpha release (`0.0.7-alpha`). The API may change and it is not recommended for production yet. Feedback and bug reports are very welcome.
>
> **Disclaimer:** community project, not officially affiliated with Turso. Built independently on the public Hrana protocol spec and the libSQL ecosystem.

</div>

---

## Why this provider

- **Familiar.** Your existing EF Core code, LINQ queries and migrations work as they do with any other provider.
- **Light.** No native binaries to ship for the connection: everything goes over HTTPS to your Turso database.
- **Reliable by construction.** LINQ translation, type mapping and migration SQL are inherited from the Sqlite provider, so they are the same battle-tested code paths. Only the connection layer is new.
- **Honest.** When a construct can't be translated for Turso, you get a clear exception, not silently wrong SQL. What works and what does not is listed on the [compatibility page](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md).

## Contents

- [Installation](#installation)
- [Quick Start](#quick-start)
- [Known limits](#known-limits)
- [Versioning](#versioning)
- [Requirements](#requirements)
- [LINQ and EF Core compatibility](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md)
- [Architecture](#architecture)
- [Project Structure](#project-structure)
- [Branch Flow](#branch-flow)
- [Resources](#resources)
- [Contributing](#contributing)

## Installation

```shell
dotnet add package EfTurso --prerelease
```

Every published version is currently an alpha, so `--prerelease` (or an explicit `--version 0.0.7-alpha`) is required.

## Quick Start

```csharp
using Microsoft.EntityFrameworkCore;
using EfTurso;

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

The connection string accepts `Server` (or `Data Source`), `Token` (or `AuthToken`) and `Database`. Values containing `;` can be quoted (`Token="..."`). An unknown key such as a typo (`Tokem=...`) throws an `ArgumentException` when the connection is opened instead of silently connecting without a token. `TursoConnectionStringBuilder.ToString()` masks the token; use its `ConnectionString` property for the real value.

### Migration lock

`Database.Migrate()` takes a lock row in `__EFMigrationsLock` so two migrators never run at once. A lock that has not been touched for 5 minutes is assumed to belong to a migrator that crashed and is taken over, and its age is measured with the server clock. The lock is not renewed while a migration runs (measured on Turso Cloud, #95: a write from a second connection waits for an open write transaction, so a heartbeat on a second connection could not renew it; the timeout is the only protection), so if one of your migrations can take longer than 5 minutes (a backfill, an index on a large table), raise it with `MigrationsLockTimeout`, otherwise a second migrator would take the lock and run in parallel with the first.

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

One risk remains: if a timeout or a lost connection hits the `COMMIT` itself, the server may have committed already, and running the unit of work again can duplicate a non-idempotent write. Make such writes idempotent (a unique key, `INSERT OR IGNORE`, an upsert) when you enable retries.

Connection string keys that tune the connection (all optional): `ConnectTimeout` (seconds to open a connection, default no limit of its own), `ConnectionLifetime` (seconds a pooled connection is reused, default 120, `0` = for ever) and `MaxResponseSize` (bytes, default 64 MiB). Commands have their own limit, see the next section.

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
- Retries: a resilience handler and `EnableRetryOnFailure` both retry. Use one of them, or keep the handler's retries off for the requests of a transaction: a handler that resends a request cannot know which statements are safe to repeat.

### Command timeout and cancellation

Every command times out after 100 seconds by default, as the fixed HTTP timeout used to. Set another limit with `UseTurso(..., o => o.CommandTimeout(seconds))` or `command.CommandTimeout`; `0` means no limit. A command that runs out of time throws a `TimeoutException`, which the retrying execution strategy treats as transient. Cancelling a token or calling `DbCommand.Cancel()` throws an `OperationCanceledException`, which is never retried. Hrana over HTTP cannot interrupt a statement the server is already running: the client stops waiting, and the server finishes or aborts the statement by itself.

### Synchronous and asynchronous calls

Prefer the async methods (`ExecuteReaderAsync`, `SaveChangesAsync`, ...) in web and other server code: a request to Turso is a network round trip, and an async call frees the thread while it waits. The synchronous methods work and send a real synchronous HTTP request, so they do not block a thread-pool thread on a hidden async operation or deadlock under a `SynchronizationContext`, but the calling thread is still held for the whole round trip. If you give the provider your own `HttpClient`, the synchronous methods wait on the async path instead, because your handlers may not support synchronous sends.

### Transactions and savepoints

A transaction runs on one Hrana stream; a command on a connection with a pending transaction must have it assigned (`command.Transaction`), which EF Core does for you. Committing or rolling back twice throws an `InvalidOperationException`. Savepoints are supported (`Save`, `Rollback(name)`, `Release`), so EF Core can make `SaveChanges` inside your own transaction recoverable. Disposing a transaction that was not completed rolls it back, waiting at most 5 seconds; if the server cannot be reached the stream is simply abandoned and the server discards the transaction.

`BeginTransaction` sends nothing: the `BEGIN` goes to the server at the head of the first request of the transaction, in the same HTTP call, which saves one round trip per transaction. A transaction in which no statement runs costs no request at all, neither to begin nor to commit, roll back or dispose. The consequence is that a problem with the server (unreachable, wrong token) is reported by the first statement and not by `BeginTransaction`. On Turso Cloud a transaction with one `INSERT` took about 1.9 round trips instead of 2.6 (measured by the `#43 benchmark` of the cloud gate). The `COMMIT` still needs its own request: when it is sent the provider cannot know that it follows the last statement, and holding the last statement back to send the two together would delay its result and its error.

### Using the ADO.NET provider directly

- **`Open()` does not contact the server.** Hrana is plain HTTP, so a wrong URL, a bad token or a network failure only appear when the first command runs. `Open()` only validates the connection string. To check reachability and credentials up front, run `SELECT 1` or read `ServerVersion` (the server's `sqlite_version()`, asked once per open connection).
- `ConnectionString` cannot change while the connection is open, and `StateChange` is raised on open and close.
- Transactions are always `Serializable` (that is what SQLite gives); any defined `IsolationLevel` is accepted and reported as such, `Chaos` and undefined values throw.
- `TursoBatch` (`connection.CreateBatch()`) sends several statements in **one request** and stops at the first failure (the statements before it have run, the ones after it have not; the exception names the failed one). A statement that does not parse fails the batch too, but whether the statements before it ran depends on the server (a local sqld rejects the whole batch first, Turso Cloud runs the earlier ones): use a transaction when that matters. `ExecuteReader` returns one result set per statement that returns columns. It is not atomic outside a transaction, and `Timeout` / `Cancel()` apply to the batch as a whole.
- Parameters are bound **by name**: `:name`, `@name` or `$name` in the SQL, and the `ParameterName` may carry one of those prefixes (only one is removed). A parameter without a name (a positional `?`) throws an `InvalidOperationException` before anything is sent, and `TursoCommand.Connection` only accepts a `TursoConnection`.
- `TursoFactory.Instance` is the `DbProviderFactory`. To resolve it by name: `DbProviderFactories.RegisterFactory("EfTurso.Data", TursoFactory.Instance);`

### Checking the database

`Database.CanConnect()` (and `CanConnectAsync()`) runs `SELECT 1`, so it is `true` only when the server is reachable and accepts the token. `EnsureCreated()` first checks the same way: a wrong token or an unreachable server fails right there with the real cause. A Turso database is created in the dashboard or CLI, so the provider never creates or deletes one (`Delete` throws `NotSupportedException`); `EnsureCreated` only creates the tables, and only when the database has none yet.

### Decimal precision

SQLite has no decimal type, so `decimal` values are stored as TEXT (exact), but the server cannot do decimal arithmetic. Arithmetic, comparisons, `%` and the aggregates `Sum`, `Average`, `Min` and `Max` over `decimal` are evaluated in the database as IEEE-754 doubles (`CAST(x AS REAL)`), which hold about 15 significant digits. Values with more digits are stored and read back exactly, but a query that computes with them can lose the trailing digits. Keep `decimal` properties to 15 significant digits or fewer if you compute with them in queries.

Equality (`==`, `!=`) between a decimal arithmetic result and a decimal value (constant, parameter or column) is evaluated on doubles too: the other side is cast to REAL. Because it compares doubles, an exact match can still fail on a result that is not exactly representable (for example `a / 3m == 0.3333333333333333m`); compare with a range (`>=` / `<=`) when you need tolerance.

## Known limits

The limits come from SQLite (EfTurso inherits its query translation) and from talking to a remote server. The full list, by area and checked against the conformance suite, is on the [compatibility page](https://github.com/GCaringi/EfTurso/blob/master/docs/COMPATIBILITY.md). The ones that matter most:

- **No `APPLY`.** A correlated collection or a `SelectMany` that needs `CROSS APPLY` / `OUTER APPLY` fails with `Translating this query requires the SQL APPLY operation, which is not supported on SQLite.` Rewrite it with a `Join`, or load in two queries.
- **`decimal` is stored exactly (as TEXT) but computed as a double** in queries: arithmetic, comparisons and `Sum` / `Average` / `Min` / `Max` keep about 15 significant digits. See [Decimal precision](#decimal-precision).
- **No user-defined functions.** Turso Cloud cannot register them, so the `ef_*` functions of the Sqlite provider are rewritten to plain SQL, and anything that would need one fails clearly.
- **Transactions are `Serializable`**, one at a time per connection, and a write from another connection waits for an open write transaction to finish. Keep transactions short.
- **Prefer the async API.** The synchronous methods send a real synchronous request, but the calling thread is held for the whole round trip to the server.
- **EF Core 10.0.x only.** The provider uses internals of the Sqlite provider, so it is limited to the range `[10.0.10, 10.1.0)`.

## Versioning

EfTurso follows [Semantic Versioning](https://semver.org/), and every release so far is a pre-release (`-alpha`, then `-beta`). While the major version is `0`, any release can contain breaking changes; they are listed under "Changed" in the [changelog](CHANGELOG.md), and the NuGet packages need `--prerelease` (or an explicit `--version`).

## Requirements

- .NET 10
- Entity Framework Core 10 (`10.0.x`). This is the only supported EF Core major version for now; the provider relies on EF Core Sqlite internals, so the dependency is limited to the range `[10.0.10, 10.1.0)` and a weekly CI job checks it against the latest 10.0.x patch.
- A [Turso Cloud](https://turso.tech) database and its auth token

> **Transport:** the server URL must use `https` (a `libsql://` URL is rewritten to `https://`). Plain `http` is accepted only for loopback hosts such as a local `sqld` (`http://localhost:8080`), so the auth token is never sent in clear text. Other schemes, malformed URLs and URLs with user info throw `ArgumentException`.

> **Errors:** server and HTTP failures are thrown as `HranaException`, which derives from `System.Data.Common.DbException`, so `catch (DbException)` works. `HranaCode` holds the error code the server returned for a failed statement (for example `SQLITE_CONSTRAINT`), `StatusCode` the HTTP status of an HTTP-level failure, and `IsTransient` is true only for the statuses 408, 425, 429 and 5xx. A truncated or malformed server response is also reported as a `HranaException`, never as a parsing exception.

> **Environment:** at runtime this project targets **Turso Cloud only**. The test suite has two tiers:
>
> - **Local (default):** unit, provider and conformance tests run against a local `sqld` container (`docker compose up -d --wait`, or `test/run-local-tests.ps1`). No account or token needed. CI runs this tier on every push and pull request.
> - **Turso Cloud (release gate):** a lite suite (unit and provider tests plus the functional tests tagged `CloudSmoke`, a few minutes) runs against a real Turso Cloud database on pushes to `rc/**` and before every NuGet publish. The full suite against the cloud takes about half an hour; run it on demand (`Cloud tests` workflow, `suite: full`) or with `TURSO_TEST_TARGET=cloud` / `test/protocol/run-cloud-tests.ps1`, which reads credentials from `test/protocol/.env` and never leaves them set in your shell.
>
> The test projects share one database and must run one after the other (`dotnet test <project>` per project, as `test/run-local-tests.ps1` and the workflows do), not in parallel through the solution file.
>
> A green local run is necessary but not sufficient: Turso Cloud sits behind an edge/proxy, so it is verified separately before any alpha, beta or release is published.

## Architecture

This provider takes advantage of the ~99% SQL compatibility between libSQL and SQLite. Instead of reinventing LINQ translation, type mapping and migrations SQL generation, it **inherits** those layers from `Microsoft.EntityFrameworkCore.Sqlite` and replaces only the **connection/protocol layer** via the Hrana protocol over HTTP.

| Layer | Source |
|---|---|
| LINQ → SQL translation | Inherited from Sqlite |
| Type mapping | Inherited from Sqlite |
| SQL generation & migrations | Inherited from Sqlite |
| Connection / protocol | `EfTurso.Data` (Hrana over HTTP) |
| EF Core integration | `EfTurso` |

## Project Structure

```text
/src
  EfTurso.Data/                        # ADO.NET layer (System.Data.Common)
  EfTurso/          # EF Core provider
/test
  EfTurso.Data.Tests/
  EfTurso.Tests/
  EfTurso.FunctionalTests/
```

## Branch Flow

- `master`: production/stable, the default branch.
- `rc/alpha`: release candidate (alpha line).
- `dev`: integration and development. New work lands here first.

Flow: `dev` → `rc/alpha` → `master`.

## Resources

- [Turso Documentation](https://docs.turso.tech)
- [Hrana Protocol Specification](https://docs.turso.tech/reference/hrana)

## Contributing

Issues and pull requests are welcome. Please read [CONTRIBUTING.md](CONTRIBUTING.md) first: it covers the technical scope and the contribution workflow. Please follow the [Code of Conduct](CODE_OF_CONDUCT.md). To report a security problem, use the private channel in [SECURITY.md](SECURITY.md), not a public issue.

## License

MIT. See [LICENSE](LICENSE).
