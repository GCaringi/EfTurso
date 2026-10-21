# Contributing to EfTurso

Thanks for considering a contribution. This document covers the technical scope of the
project (what it is and isn't trying to do) and the practical workflow for submitting changes.

## Contents

- [Project scope](#project-scope)
- [How it works, briefly](#how-it-works-briefly)
- [Repository layout](#repository-layout)
- [Ways to contribute](#ways-to-contribute)
- [Branch flow](#branch-flow)
- [Setting up a dev environment](#setting-up-a-dev-environment)
- [Running the tests](#running-the-tests)
- [Submitting a change](#submitting-a-change)
- [AI-assisted contributions](#ai-assisted-contributions)
- [Non-goals](#non-goals)

## Project scope

`EfTurso` is an Entity Framework Core 10 provider for
[Turso](https://turso.tech)/libSQL. The goal is to let application code use idiomatic
C#, LINQ, `DbContext`, migrations, against a Turso Cloud database, without hand-writing
SQL for common cases.

**v1 priority (non-negotiable, comes before anything else):** correctly translate the
~90% of everyday query/schema shapes:

- `SELECT` (filters, projections, ordering, paging, basic aggregates), `INSERT`/`UPDATE`/`DELETE`
- Primary keys, foreign keys, indexes
- 1:1, 1:N, N:N relationships (`Include`, navigation properties)

Everything else, vector search, embedded replicas, database-per-tenant/branching, is
future work, not v1.

**Target:** libSQL via **Turso Cloud**, reached through the **Hrana** protocol.
**Not a target (for now):** "Turso Database" (the from-scratch Rust engine): it's still
in beta with concurrent writes not yet stable. Building on a moving base isn't worth the
risk at this stage; this gets re-evaluated once that engine is stable.

## How it works, briefly

Turso/libSQL is ~99% SQL-compatible with SQLite. That means the most expensive layer of an
EF Core provider, LINQ→SQL translation and type mapping, doesn't need to be written from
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
EfTurso                (replaces ONLY the connection/execution layer)
        │
        ▼
EfTurso.Data                               (ADO.NET provider: TursoConnection /
        │                                 TursoCommand / TursoDataReader / TursoTransaction)
        ▼
HranaHttpClient  →  POST https://<db>-<org>.turso.io/v2/pipeline  →  Turso Cloud
```

A few protocol details worth knowing before touching `EfTurso.Data`:

- Hrana's `/v2/pipeline` endpoint is stateful only within **a single HTTP call**: session
  state (e.g. `PRAGMA foreign_keys = OFF`) set in one call is **not** reliably visible in a
  later call, even when reusing the same `baton`. Any sequence of statements where one
  depends on state set by another **must** be sent as a single batch (multiple `stmt`
  entries in one `requests` array), via `HranaHttpClient.ExecuteBatchAsync` /
  `TursoConnection.ExecuteBatchAsync`, never as separate ADO.NET commands.
- A single `stmt` accepts **exactly one SQL statement**, never `;`-separated multi-statement
  text; the server rejects it with `SQL_MANY_STATEMENTS`.
- Values are wrapped with a type tag (64-bit integers travel as JSON strings to avoid
  precision loss), check the exact value-object shape before touching the encoder/decoder.

If you're changing anything under `src/EfTurso.Data/HranaHttpClient.cs`, validate the
behavior against Turso Cloud with `curl` first, then encode it, don't guess at the protocol.

## Repository layout

```text
/src
  EfTurso.Data/                        # ADO.NET layer (System.Data.Common)
  EfTurso/          # EF Core provider
/test
  EfTurso.Data.Tests/
  EfTurso.FunctionalTests/   # inherits fixtures from EFCore.Specification.Tests
  EfTurso.Tests/
```

Runnable usage examples are intentionally **not** part of this repository; they will live in a
separate sample repository, unrelated to the library itself. Please don't add sample apps here.

Rule of thumb: if something is already handled by inheriting from the Sqlite provider, reuse
it, don't reimplement it. Needing to duplicate/rewrite one of
`SqliteTypeMappingSource`/`SqliteSqlGenerationHelper`/`SqliteQuerySqlGenerator`/
`SqliteMigrationsSqlGenerator` is a signal to stop and understand why before proceeding.

## Ways to contribute

- **Report a bug**: open a GitHub issue with the EF Core / .NET versions, a minimal `DbContext`
  and LINQ query (or schema) that reproduces it, the SQL or exception you got, and what you
  expected. Never paste your Turso auth token or full database URL.
- **Request a feature or ask a question**: open an issue first and describe the use case. For
  anything outside the [v1 scope](#project-scope), expect it to be tagged as future work.
- **Send a fix or improvement**: follow [Submitting a change](#submitting-a-change). For
  anything bigger than a small fix, discuss it in an issue before writing code.
- **Improve docs**: typo and clarity fixes to `README.md` / `CONTRIBUTING.md` are welcome as
  direct PRs.

## Branch flow

- `master`: production/stable, the default branch; tagged releases come from here.
- `rc/alpha`: release candidate (alpha line); only promoted from `dev`, stabilisation fixes only.
- `dev`: integration/development; **new work lands here first**.

Flow: `dev` → `rc/alpha` → `master`. Open pull requests against `dev` (never directly against
`rc/alpha` or `master`; maintainers handle promotion).

## Setting up a dev environment

- .NET 10 SDK
- `dotnet-ef` 10.x: `dotnet tool install --global dotnet-ef`
- A [Turso Cloud](https://turso.tech) database and its auth token: **there is no local
  `sqld`/Docker workflow yet** (tracked in
  [#2](https://github.com/GCaringi/EfTurso/issues/2)); all tests
  run against a real Turso Cloud database.

## Running the tests

```shell
dotnet test
```

Functional/conformance tests against Turso Cloud read credentials from
`test/protocol/.env` (never left set in your shell), see
`test/protocol/run-cloud-tests.ps1` for the scoped test launcher.

## Submitting a change

1. Branch off `dev`.
2. Keep the change scoped, prefer several small PRs over one large one.
3. Add or update tests for the behavior you're changing; if you're adding LINQ/EF construct
   support, add a test that exercises it against Turso Cloud.
4. If a construct turns out **not translatable** to Turso/libSQL, don't silently drop it:
   the provider should fail loudly (a clear exception explaining why), not fall back to
   incorrect SQL, and call it out explicitly in your PR description.
5. Open the PR against `dev`, fill in the PR template (including an explanation of the code you wrote) and link the issue it addresses. CI
   runs build + unit tests automatically; cloud-gated tests are run by a maintainer.
6. Expect review feedback, PRs are merged once CI is green and a maintainer approves.

## AI-assisted contributions

Using AI tools (Claude, Copilot, ChatGPT, ...) is fine, for maintainers and external
contributors alike. The same rules apply as for any other contribution:

- You are the author and you are responsible for every line. Read it, understand it and run it
  before opening the PR.
- The PR description must explain **what you changed in the code and why**, in your own
  words: new types and methods, behavior changes, design choices and rejected alternatives.
  Do not paste unreviewed AI output as the explanation.
- Declare the AI usage in the "AI assistance" section of the PR template.
- Everything written in the repository (code, comments, commits, issues, PRs, docs) is in English.

PRs with a missing, generic or inaccurate explanation may be sent back without a code review.

## Non-goals

- No SQL generator written from scratch (see [How it works](#how-it-works-briefly)).
- No support for the "Turso Database" engine until it's out of beta.
- No WebSocket transport before the HTTP `/v2/pipeline` path is solid.
- No chasing 100% EF Core conformance, even mature providers (Npgsql, Pomelo) don't claim that.

## License

By contributing, you agree your contribution is licensed under the project's [MIT license](LICENSE).
