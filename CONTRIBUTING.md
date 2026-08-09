# Contributing to Turso.EntityFrameworkCore

Thanks for considering a contribution. This document covers the technical scope of the
project (what it is and isn't trying to do) and the practical workflow for submitting changes.

## Contents

- [Project scope](#project-scope)
- [How it works, briefly](#how-it-works-briefly)
- [Repository layout](#repository-layout)
- [Branch flow](#branch-flow)
- [Setting up a dev environment](#setting-up-a-dev-environment)
- [Running the tests](#running-the-tests)
- [Submitting a change](#submitting-a-change)
- [Non-goals](#non-goals)

## Project scope

`Turso.EntityFrameworkCore` is an Entity Framework Core 10 provider for
[Turso](https://turso.tech)/libSQL. The goal is to let application code use idiomatic
C# — LINQ, `DbContext`, migrations — against a Turso Cloud database, without hand-writing
SQL for common cases.

**v1 priority (non-negotiable, comes before anything else):** correctly translate the
~90% of everyday query/schema shapes:

- `SELECT` (filters, projections, ordering, paging, basic aggregates), `INSERT`/`UPDATE`/`DELETE`
- Primary keys, foreign keys, indexes
- 1:1, 1:N, N:N relationships (`Include`, navigation properties)

Everything else — vector search, embedded replicas, database-per-tenant/branching — is
future work, not v1.

**Target:** libSQL via **Turso Cloud**, reached through the **Hrana** protocol.
**Not a target (for now):** "Turso Database" (the from-scratch Rust engine) — it's still
in beta with concurrent writes not yet stable. Building on a moving base isn't worth the
risk at this stage; this gets re-evaluated once that engine is stable.

## How it works, briefly

Turso/libSQL is ~99% SQL-compatible with SQLite. That means the most expensive layer of an
EF Core provider — LINQ→SQL translation and type mapping — doesn't need to be written from
scratch: it's **inherited** from `Microsoft.EntityFrameworkCore.Sqlite`. The only layer this
project actually implements is **connection/protocol**.

```
User code (LINQ, DbContext, SaveChanges)
        │
        ▼
Microsoft.EntityFrameworkCore            (core: change tracking, LINQ provider, ...)
        │
        ▼
Microsoft.EntityFrameworkCore.Sqlite     (reused almost as-is: type mapping, SQL
        │                                 generation, LINQ→SQL translation, migrations)
        ▼
Turso.EntityFrameworkCore                (replaces ONLY the connection/execution layer)
        │
        ▼
Turso.Data                               (ADO.NET provider: TursoConnection /
        │                                 TursoCommand / TursoDataReader / TursoTransaction)
        ▼
HranaHttpClient  →  POST https://<db>-<org>.turso.io/v2/pipeline  →  Turso Cloud
```

A few protocol details worth knowing before touching `Turso.Data`:

- Hrana's `/v2/pipeline` endpoint is stateful only within **a single HTTP call**: session
  state (e.g. `PRAGMA foreign_keys = OFF`) set in one call is **not** reliably visible in a
  later call, even when reusing the same `baton`. Any sequence of statements where one
  depends on state set by another **must** be sent as a single batch (multiple `stmt`
  entries in one `requests` array), via `HranaHttpClient.ExecuteBatchAsync` /
  `TursoConnection.ExecuteBatchAsync` — never as separate ADO.NET commands.
- A single `stmt` accepts **exactly one SQL statement** — never `;`-separated multi-statement
  text; the server rejects it with `SQL_MANY_STATEMENTS`.
- Values are wrapped with a type tag (64-bit integers travel as JSON strings to avoid
  precision loss) — check the exact value-object shape before touching the encoder/decoder.

If you're changing anything under `src/Turso.Data/HranaHttpClient.cs`, validate the
behavior against Turso Cloud with `curl` first, then encode it — don't guess at the protocol.

## Repository layout

```text
/src
  Turso.Data/                        # ADO.NET layer (System.Data.Common)
  Turso.EntityFrameworkCore/          # EF Core provider
/test
  Turso.Data.Tests/
  Turso.EntityFrameworkCore.FunctionalTests/   # inherits fixtures from EFCore.Specification.Tests
  Turso.EntityFrameworkCore.Tests/
/samples
  Turso.Sample.Blog/                  # console demo (User/UserDetail/Post)
  Turso.Sample.Api/                   # ASP.NET Core minimal API demo (1:1, 1:n, n:1, n:n + migrations)
```

Rule of thumb: if something is already handled by inheriting from the Sqlite provider, reuse
it — don't reimplement it. Needing to duplicate/rewrite one of
`SqliteTypeMappingSource`/`SqliteSqlGenerationHelper`/`SqliteQuerySqlGenerator`/
`SqliteMigrationsSqlGenerator` is a signal to stop and understand why before proceeding.

## Branch flow

- `master` — production/stable, the default branch.
- `pre-prod` — release candidate / staging.
- `qa` — test/verification environment.
- `dev` — integration/development; **new work lands here first**.

Flow: `dev` → `qa` → `pre-prod` → `master`. Open pull requests against `dev`.

## Setting up a dev environment

- .NET 10 SDK
- `dotnet-ef` 10.x: `dotnet tool install --global dotnet-ef`
- A [Turso Cloud](https://turso.tech) database and its auth token — **there is no local
  `sqld`/Docker workflow yet** (tracked in
  [#2](https://github.com/GCaringi/Turso.EntityFrameworkCore/issues/2)); all tests and
  samples run against a real Turso Cloud database.

## Running the tests

```shell
dotnet test
```

Functional/conformance tests against Turso Cloud read credentials from
`test/protocol/.env` (never left set in your shell) — see
`test/protocol/run-cloud-tests.ps1` for the scoped test launcher.

## Submitting a change

1. Branch off `dev`.
2. Keep the change scoped — prefer several small PRs over one large one.
3. Add or update tests for the behavior you're changing; if you're adding LINQ/EF construct
   support, add a test that exercises it against Turso Cloud.
4. If a construct turns out **not translatable** to Turso/libSQL, don't silently drop it:
   the provider should fail loudly (a clear exception explaining why), not fall back to
   incorrect SQL — and call it out explicitly in your PR description.
5. Open the PR against `dev`. CI runs build + unit tests automatically.

## Non-goals

- No SQL generator written from scratch (see [How it works](#how-it-works-briefly)).
- No support for the "Turso Database" engine until it's out of beta.
- No WebSocket transport before the HTTP `/v2/pipeline` path is solid.
- No chasing 100% EF Core conformance — even mature providers (Npgsql, Pomelo) don't claim that.

## License

By contributing, you agree your contribution is licensed under the project's [MIT license](LICENSE).
