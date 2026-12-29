# Contributing to EfTurso

Thanks for considering a contribution. This document covers the technical scope of the
project (what it is and isn't trying to do) and the practical workflow for submitting changes.

By taking part you agree to the [Code of Conduct](CODE_OF_CONDUCT.md). Report a security problem privately, never in a public issue: see [SECURITY.md](SECURITY.md).

## Contents

- [Project scope](#project-scope)
- [How it works, briefly](#how-it-works-briefly)
- [Repository layout](#repository-layout)
- [Ways to contribute](#ways-to-contribute)
- [Branch flow](#branch-flow)
- [Setting up a dev environment](#setting-up-a-dev-environment)
- [Running the tests](#running-the-tests)
- [Submitting a change](#submitting-a-change)
- [Release notes](#release-notes)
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

**Target:** libSQL via **Turso Cloud**, reached through the **Hrana** protocol, and local SQLite files.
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
EfTurso.Client                            (ADO.NET provider: TursoConnection /
        │                                 TursoCommand / TursoDataReader / TursoTransaction)
        ▼
HranaHttpClient  →  POST https://<db>-<org>.turso.io/v3/pipeline  →  Turso Cloud
```

With `Data Source=app.db` the last step is `SqliteClient`, in `EfTurso.Data`, which calls the native SQLite library. Both
implement `ITursoClient`, so everything above them is the same code. With `UseTursoDatabase` it is `TursoDatabaseClient`, in
`EfTurso.Database.Data`. The two local clients share `LocalClient`, in `EfTurso.Client`.

**One provider, two packages.** `EfTurso.Database` compiles the files of `src/EfTurso` with the constant `TURSO_DATABASE`,
which only changes the namespace and a few names. A new file there needs the same `#if TURSO_DATABASE` around its namespace,
and the namespaces of the project go in the `Using` items of both `.csproj` files, not in the file. The test projects
`EfTurso.Database.Provider.Tests` and `EfTurso.Database.FunctionalTests` compile the tests of `EfTurso` in the same way.

A few protocol details worth knowing before touching `EfTurso.Client`:

- Hrana's `/v3/pipeline` endpoint is stateful only within **a single HTTP call**: session
  state (e.g. `PRAGMA foreign_keys = OFF`) set in one call is **not** reliably visible in a
  later call, even when reusing the same `baton`. Any sequence of statements where one
  depends on state set by another **must** be sent as a single batch (multiple `stmt`
  entries in one `requests` array), via `HranaHttpClient.ExecuteBatchAsync` /
  `TursoConnection.ExecuteBatchAsync`, never as separate ADO.NET commands.
- Migrations that rebuild a table (`AlterColumn`, dropping a column or a foreign key, ...) go through
  EF's SQLite generator, which emits `PRAGMA foreign_keys` statements around the copy. The provider sends
  `PRAGMA foreign_keys=ON` only at the head of the request that opens a stream (#269), before those; `TursoTableRebuildMigrationTests` checks the rebuild against a real server, so run it
  when you change how commands, transactions or streams are sent.
- A single `stmt` accepts **exactly one SQL statement**, never `;`-separated multi-statement
  text; the server rejects it with `SQL_MANY_STATEMENTS`, before running any of it. `ExecuteNonQuery`
  relies on that to send such a text again as a `sequence` request, which has no parameters and returns
  neither rows nor counts (`CloudScriptTests` checks it on the server).
- Values are wrapped with a type tag (64-bit integers travel as JSON strings to avoid
  precision loss), check the exact value-object shape before touching the encoder/decoder.

If you're changing anything under `src/EfTurso.Client/HranaHttpClient.cs`, validate the
behavior against Turso Cloud with `curl` first, then encode it, don't guess at the protocol.

## Repository layout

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
  EfTurso.FunctionalTests/   # inherits fixtures from EFCore.Specification.Tests
  EfTurso.Tests/
  EfTurso.Database.Tests/
  EfTurso.Database.Provider.Tests/
  EfTurso.Database.FunctionalTests/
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

### One line per .NET version

Each supported .NET version has its own branches and its own version of the two packages, so that work
for one cannot affect the other (#164). The major version of the packages follows EF Core.

| Line | Development | Candidate | Stable | Packages |
| --- | --- | --- | --- | --- |
| .NET 10, EF Core 10 | `dev` | `rc/alpha` | `master` | 10.x |
| .NET 11, EF Core 11 | `dev-net11` | `rc/net11` | `stable-net11` | 11.x |

Changes only move forward, `dev` → `dev-net11`, never back:

- A fix or feature for both lines goes to `dev` first. A maintainer then merges `dev` into `dev-net11`,
  after each change rather than in bulk.
- Work that only concerns .NET 11 or EF Core 11 branches off `dev-net11`, and its pull request targets it.

`global.json` selects the SDK of the line, also when a newer one is installed: a newer SDK brings another
compiler and other analyzer rules.

## Setting up a dev environment

- .NET 10 SDK (.NET 11 SDK on `dev-net11`); both can be installed side by side
- `dotnet-ef` 10.x: `dotnet tool install --global dotnet-ef`
- [Docker](https://www.docker.com/) (Docker Desktop on Windows/macOS): the tests run against a
  local `sqld` container, no Turso account needed.
- Optional, only to run the release-gate suite yourself: a dedicated
  [Turso Cloud](https://turso.tech) test database and its auth token. Never use a production
  database: the suite drops and recreates its schema.

## Running the tests

The suite has two tiers.

**Local (default, what you run while developing and what CI runs on every push and PR):**

```shell
docker compose up -d --wait     # start sqld on http://localhost:8080 (no auth)
dotnet test                     # unit, provider and conformance tests (~1 minute)
docker compose down -v          # stop it and wipe its data
```

On Windows, `test/run-local-tests.ps1` does all three steps and always tears the container down
(`-Filter "FullyQualifiedName~..."` narrows the run, `-KeepRunning` leaves `sqld` up for faster
re-runs). If no server answers at `http://localhost:8080` (override with `TURSO_LOCAL_URL`), the
integration and conformance tests are *skipped* with a message telling you to start it.

**On a local SQLite file** (no server; CI runs it on Linux and Windows on every push and PR, and on macOS when the workflow is started by hand):

```shell
TURSO_TEST_TARGET=sqlite dotnet test test/EfTurso.FunctionalTests
```

**On a local Turso Database file** (no server; CI runs them on the same systems):

```shell
dotnet test test/EfTurso.Database.Tests
dotnet test test/EfTurso.Database.Provider.Tests
dotnet test test/EfTurso.Database.FunctionalTests
```

**On Turso Database behind a server** (CI runs it too). `sqld` is libSQL, so `test/turso-database-server` puts a small HTTP
server of ours in front of the real engine. It covers SQL and not the protocol, which is written there: it does not replace a
run on Turso Cloud.

```shell
docker compose --profile turso-database up -d --build --wait turso-database   # http://127.0.0.1:8081
TURSO_TEST_TARGET=turso-database dotnet test test/EfTurso.Client.Tests
TURSO_TEST_TARGET=turso-database dotnet test test/EfTurso.Database.FunctionalTests
```

The C interface of the engine changes between versions, so the version of `Turso.Data.Native` is exact. To raise it, compare
the declarations in `TursoDatabaseNativeMethods.cs` with the new `turso.h` first.

**The compatibility page** ([docs/COMPATIBILITY.md](docs/COMPATIBILITY.md)) lists what the conformance suite shows works and what does not. When you add, remove or change an override that uses `UnsupportedQueryAssert` (or `AssertApplyNotSupported` in the bulk updates), or when a full Turso Cloud run changes its totals, update the page in the same pull request.

**NativeAOT smoke test:** `EfTurso.Client`, `EfTurso.Data` and `EfTurso.Database.Data` must stay compatible with trimming and NativeAOT. The build reports most problems; to check a real native executable, with `sqld` running:

```shell
dotnet publish test/EfTurso.AotSmokeTest -c Release -o bin/aot
bin/aot/EfTurso.AotSmokeTest
```

It needs the [prerequisites of NativeAOT](https://aka.ms/nativeaot-prerequisites) (a C++ toolchain; on Windows use a Developer Command Prompt). The CI runs it on every pull request.

**Turso Cloud (release gate):**

```shell
TURSO_TEST_TARGET=cloud TURSO_URL=https://<db>-<org>.turso.io TURSO_TOKEN=<token> dotnet test
```

or run `test/protocol/run-cloud-tests.ps1`, which reads the credentials from `test/protocol/.env`
(copy `.env.example`) and never leaves them set in your shell. It takes about 30 minutes (the whole
suite over the cloud round trips). CI runs a **lite** gate (`.github/workflows/cloud-tests.yml`: unit
and provider tests plus the classes tagged `[Trait("Category", "CloudSmoke")]`, a few minutes) on
pushes to `rc/**` and before every NuGet publish, using the `TURSO` environment secrets; it never runs
on pull requests. The full suite against the cloud is a manual run of the same workflow
(Actions > Cloud tests > Run workflow > `suite: full`); run it before a beta or stable release.

**A green local or CI run against `sqld` is necessary but not sufficient.** Turso Cloud sits behind
an edge/proxy, and several protocol bugs (session state across HTTP calls, unpadded base64 BLOBs,
stream generation mismatches) only showed up there. A Turso Cloud run is required before merging
changes that touch the wire protocol (`src/EfTurso.Client`) and before tagging any alpha, beta or
release; for a protocol change, run it yourself or ask a maintainer to.

## Submitting a change

1. Branch off `dev` (or `dev-net11`, see [One line per .NET version](#one-line-per-net-version)).
2. Keep the change scoped, prefer several small PRs over one large one.
3. Add or update tests for the behavior you're changing; if you're adding LINQ/EF construct
   support, add a test that exercises it (it runs against the local `sqld` by default).
4. If a construct turns out **not translatable** to Turso/libSQL, don't silently drop it:
   the provider should fail loudly (a clear exception explaining why), not fall back to
   incorrect SQL, and call it out explicitly in your PR description.
5. Open the PR against `dev`, fill in the PR template (including an explanation of the code you wrote) and link the issue it addresses. CI
   builds and runs the whole suite against a local `sqld` container automatically; the Turso Cloud
   run is done by the release gate (and by a maintainer for protocol changes).
6. The packages under `src/` build with analyzers on and warnings as errors (`src/Directory.Build.props`,
   `.editorconfig`), so a new warning fails the build. Fix it, or suppress it narrowly with a comment
   that says why.
7. Expect review feedback, PRs are merged once CI is green and a maintainer approves.

## Release notes

The notes of a GitHub Release are the `CHANGELOG.md` section of that version, followed by the list
of pull requests and the compare link that GitHub generates. In the pull request that prepares a
release (maintainers):

1. Rename `[Unreleased]` to `## [<version>] - <date>` and open a new, empty `[Unreleased]` above it.
2. At the bottom of the file, add the `[<version>]: .../compare/v<previous>...v<version>` link and
   point `[Unreleased]` at `v<version>...HEAD`.
3. Mark each top-level entry that breaks something with `**Breaking ...:**` and give its issue
   number: the notes then open with a **Breaking changes** call-out.
4. Preview the notes: `bash .github/scripts/release-notes.sh <version>`.

The `Release` workflow runs the same script on the tag and stops before the cloud gate and before
publishing when the section is missing or empty. To correct the notes of a published release (the
second command adds the generated list again):

```shell
bash .github/scripts/release-notes.sh <version> > notes.md
gh api "repos/{owner}/{repo}/releases/generate-notes" -f tag_name=v<version> --jq .body >> notes.md
gh release edit v<version> --notes-file notes.md
```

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
- No WebSocket transport before the HTTP `/v3/pipeline` path is solid.
- No chasing 100% EF Core conformance, even mature providers (Npgsql, Pomelo) don't claim that.

## License

By contributing, you agree your contribution is licensed under the project's [MIT license](LICENSE).

## Docs check

A pull request into `dev` that changes `src/` must also change `CHANGELOG.md` (a line under `[Unreleased]`) and `README.md`, or tick "README not affected" in the PR description. The `Docs check` workflow (`.github/workflows/docs-check.yml`) enforces this; release and sync PRs are not checked.
