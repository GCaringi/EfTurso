# LINQ and EF Core compatibility

What works with EfTurso, what does not, and why. Read this before you hit an exception.

EfTurso reuses the query translation, type mapping and migrations SQL of `Microsoft.EntityFrameworkCore.Sqlite` (EF Core 11.0.x) and replaces only the connection layer. So its limits are the limits of the SQLite pipeline, plus the few things a network database changes. When a construct cannot be translated you get an exception that says so, never silently wrong SQL.

This page is checked against the conformance suite: the official EF Core Northwind and update test bases, run against a real server. Last full run on a local `sqld`: 16 December 2026 (.NET 11 line, `11.0.0-alpha.1`), **2350 passed, 0 failed, 9 not executed** (skipped, see [Tests that are not run](#tests-that-are-not-run)). The .NET 11 line has not had a full run on Turso Cloud yet.

## Legend

| Status | Meaning |
| --- | --- |
| **Supported** | Works, and a conformance test covers it. |
| **Partial** | Works with a limit you should know about. |
| **Unsupported** | Fails with an exception. A conformance test pins the exact message, so the limit is documented and a change in behavior is noticed. |
| **Not available** | The provider or SQLite has no such feature. |
| **Not run** | The test that would cover it is skipped, so the behavior is not verified. |

Unsupported items are limits of the SQLite query pipeline (EF Core's own Sqlite provider fails on the same queries with the same messages), so they have no issue of their own: they would be fixed upstream, not in EfTurso. Where an item has an upstream issue, it is linked.

## Querying

| Area | Status | Notes |
| --- | --- | --- |
| `Where`, `OrderBy`, `Skip`/`Take`, `Distinct`, `Contains`, string, math and date functions | Supported | 424 `Where` conformance tests, 390 `Select` tests. |
| Projections, anonymous types, `Select` into DTOs | Supported | |
| Joins, `GroupJoin`, `SelectMany` over a navigation | Supported | |
| Set operations (`Union`, `Concat`, `Intersect`, `Except`) | Supported | Not inside a collection projection, see below. |
| Raw SQL (`FromSql`, `ExecuteSql`) | Supported | Named parameters (`@name`, `:name`, `$name`) only; positional `?` is rejected. |
| Correlated collection or `SelectMany` that needs `CROSS APPLY` / `OUTER APPLY` | **Unsupported** | `Translating this query requires the SQL APPLY operation, which is not supported on SQLite.` Rewrite with an explicit `Join`, or load in two queries. 36 conformance tests pin this. |
| Collection projection after `Distinct` or `GroupBy` without the identifying columns | **Unsupported** | `Unable to translate a collection subquery in a projection since either parent or the subquery doesn't project necessary information...` Project the key of the outer entity too. |
| Member access on a constructor call that has to be evaluated on the client | **Unsupported** | `The LINQ expression '...' could not be translated.` Call `AsEnumerable()` before the member access. |
| `Reverse()` inside a projection subquery or `SelectMany` with `Take` | **Unsupported** | Needs APPLY. |
| `Take` on a correlated collection, nested collection projections several levels deep | **Unsupported** | Needs APPLY. |

## Relationships and `Include`

| Area | Status | Notes |
| --- | --- | --- |
| `Include` / `ThenInclude`, single query | Supported | 236 conformance tests. |
| `AsSplitQuery()`, with and without tracking | Supported | 236 tests each. |
| Filtered `Include` with ordering, or with `OUTER APPLY` / `CROSS APPLY` in the filter | **Unsupported** | APPLY. 4 tests per include suite pin this. |

## Grouping and aggregates

| Area | Status | Notes |
| --- | --- | --- |
| `GroupBy` with `Count`, `Sum`, `Average`, `Min`, `Max` over `int`, `long`, `double` | Supported | 560 conformance tests. |
| The same aggregates over `decimal` | **Partial** | Evaluated as doubles (`CAST(x AS REAL)`), about 15 significant digits. See [Types](#types). |
| `GroupBy` followed by a correlated subquery or a collection (11 shapes) | **Unsupported** | APPLY. |

## Bulk operations

| Area | Status | Notes |
| --- | --- | --- |
| `ExecuteUpdate`, `ExecuteDelete` | Supported | 185 conformance tests. |
| Bulk operations that need APPLY (`Delete_with_cross_apply`, `Update_with_outer_apply_set_constant`, ...) | **Unsupported** | 6 tests pin the APPLY message. |
| `ExecuteUpdate` over joins that become an `UPDATE ... FROM ... JOIN` (2 tests) | **Not run** | Skipped in this repository because of [dotnet/efcore#28886](https://github.com/dotnet/efcore/issues/28886) (the SQLite engine mishandles that SQL). |

## Saving changes and concurrency

| Area | Status | Notes |
| --- | --- | --- |
| `SaveChanges` / `SaveChangesAsync`, inserts, updates, deletes, generated keys | Supported | Uses `RETURNING`, or `INSERT` and `SELECT` for a table with `UseSqlReturningClause(false)`. Up to 500 rows per request (README, "Saving many rows"). 62 update conformance tests. |
| Transactions | Supported | Always `Serializable`, whatever level you ask for (`Chaos` is rejected). The `BEGIN` travels with the first statement, so an empty transaction costs no request. |
| Length of a transaction | **Partial** | Turso Cloud rolls back a transaction that sends no request for more than 10 seconds; the retry strategy runs it again. The documented limit of 5 seconds for a whole transaction was not enforced when measured (README, "Transactions and savepoints"). |
| Savepoints | Supported | EF Core uses them to make `SaveChanges` recoverable inside your own transaction. |
| Nested or parallel transactions on one connection | Not available | SQLite has none; the provider rejects the second `BeginTransaction`. |
| Optimistic concurrency with a concurrency token | Supported | As in the Sqlite provider. There is no database-generated row version (SQLite has none): maintain the token yourself. |
| Concurrent writers | **Partial** | A write from a second connection waits for an open write transaction to finish (measured on Turso Cloud). A long transaction delays other writers. |
| Automatic retry of transient failures | Supported | Opt-in with `EnableRetryOnFailure`; see the README. |

## Migrations

| Area | Status | Notes |
| --- | --- | --- |
| `Database.Migrate()` / `MigrateAsync()`, `dotnet ef migrations`, `dotnet ef database update` | Supported | Design-time services included. |
| Migration lock | Supported | One migrator at a time, with a configurable timeout (README, "Migration lock"). |
| Operations SQLite cannot do in place (changing a column, dropping a column, adding a foreign key to an existing table) | Supported | EF rebuilds the table; checked against a real server, including that a failure half way is rolled back. |
| `EnsureCreated`, `EnsureDeleted` | **Partial** | `EnsureCreated` works. `EnsureDeleted` and `Database.Delete()` throw: delete a Turso Cloud database from the dashboard or the CLI. |
| Sequences (`HasSequence`, `UseHiLo`) and database schemas | Not available | SQLite has neither. |

## Types

| CLR type | Storage | Notes |
| --- | --- | --- |
| `bool`, `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, enums | INTEGER | |
| `ulong` | INTEGER | Values above `long.MaxValue` are stored as their two's complement. |
| `double`, `float` | REAL | `NaN` and the infinities are stored as NULL, as SQLite does. |
| `Half` | REAL | Entity properties, ADO.NET parameters and `GetFieldValue<Half>`. `NaN` and the infinities are stored as NULL. In a query, compare with a variable and not with a constant: EF Core writes the constant `(Half)0.1` as `0.099975586`, which is not the stored value, so `==` finds no row. The Sqlite provider of EF Core does the same. |
| `decimal` | TEXT | Stored and read exactly. **Partial** for queries: arithmetic, comparisons, `%` and aggregates are done as doubles (about 15 significant digits). See the README, "Decimal precision". |
| `string`, `char` | TEXT | |
| `Guid` | TEXT | Upper case. |
| `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` | TEXT | ISO formats of the Sqlite provider. |
| `byte[]` | BLOB | |
| Any other CLR type | Not available | `The parameter value type '...' is not supported by the Turso provider.` Use a value converter. |

## ADO.NET (`EfTurso.Data`)

| Area | Status | Notes |
| --- | --- | --- |
| Text commands, parameters by name, readers, batches (`DbBatch`) | Supported | |
| Other `CommandType` values (`StoredProcedure`, `TableDirect`) | Not available | Only `CommandType.Text`. |
| `ChangeDatabase` | Not available | One database per connection string. |
| Positional `?` parameters | Not available | Use `@name`, `:name` or `$name`. |

## Tests that are not run

The run of 16 December 2026 reports 9 tests as "not executed". Each is skipped with the number of an open issue of `dotnet/efcore`. Nobody knows whether these queries would work on Turso, because they are never executed; the cases below are not claimed to be supported.

| Test | Skipped because | Skipped by |
| --- | --- | --- |
| `GroupBy_aggregate_from_multiple_query_in_same_projection`, `..._3` | [dotnet/efcore#27130](https://github.com/dotnet/efcore/issues/27130): simplifying `Count(*)` with several `GroupBy` can give a wrong result | EF Core test base |
| `GroupBy_aggregate_left_join_GroupBy_aggregate_left_join` | [dotnet/efcore#27480](https://github.com/dotnet/efcore/issues/27480): `GroupBy` with `DefaultIfEmpty` over a subquery turns its left joins into inner joins | EF Core test base |
| `GroupBy_with_group_key_being_navigation_with_complex_projection` | [dotnet/efcore#29014](https://github.com/dotnet/efcore/issues/29014): expanding navigations on a grouping key | EF Core test base |
| `Delete_GroupBy_Where_Select` | [dotnet/efcore#28525](https://github.com/dotnet/efcore/issues/28525): bulk delete on the result of `First` in a projection | EF Core test base |
| `Delete_GroupBy_Where_Select_2`, `Update_Where_GroupBy_First_set_constant_2` | [dotnet/efcore#26753](https://github.com/dotnet/efcore/issues/26753): property binding on the entity returned by `grouping.First` | EF Core test base |
| `Update_with_cross_join_left_join_set_constant`, `Update_with_two_inner_joins` | [dotnet/efcore#28886](https://github.com/dotnet/efcore/issues/28886): SQLite generates invalid SQL when the predicate of a left join uses a column of the table being updated | this repository, as the Sqlite provider's own tests do |

The first seven are skipped inside EF Core's own test assemblies (the numbers are in `Microsoft.EntityFrameworkCore.Specification.Tests`), so they are bugs of EF Core and not limits of EfTurso. I did not run another provider to check that it skips them too.

## Keeping this page in step with the tests

The Unsupported rows come from the overrides in `test/EfTurso.FunctionalTests/Query/` and `BulkUpdates/` that use `UnsupportedQueryAssert` (and `AssertApplyNotSupported` for bulk updates). If you add, remove or change one of them, or a full Turso Cloud run changes its totals, update the rows and the numbers here in the same pull request.
