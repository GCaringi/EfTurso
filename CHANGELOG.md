# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project
adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.0.1-alpha]

First public alpha.

### Added
- `Turso.Data`: ADO.NET provider (`TursoConnection`, `TursoCommand`, `TursoDataReader`,
  `TursoTransaction`) over the Hrana `/v2/pipeline` HTTP protocol, with batch execution.
- `Turso.EntityFrameworkCore`: EF Core 10 provider, enabled with `UseTurso(...)`. LINQ translation,
  type mapping, SQL generation and migrations are inherited from the Sqlite provider.
- Design-time services for `dotnet ef` and a migrations history repository with lock handling.
- Retry execution strategy for transient network errors.
- Unit tests and a cloud-gated functional/conformance suite.

### Known limitations
- Turso Cloud only; no local `sqld` workflow yet (#2).
- Some aggregates over `GroupBy` fail with `no such function: ef_sum` (#7).
- Depends on EF Core internals; only EF Core 10.x is supported.

[Unreleased]: https://github.com/GCaringi/Turso.EntityFrameworkCore/compare/v0.0.1-alpha...HEAD
[0.0.1-alpha]: https://github.com/GCaringi/Turso.EntityFrameworkCore/releases/tag/v0.0.1-alpha
