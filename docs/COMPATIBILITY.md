# LINQ and EF Core compatibility

What works with EfTurso, what does not, and why. Read this before you hit an exception.

The page is about Turso Cloud. The same conformance suite also runs on a [local SQLite file](https://github.com/GCaringi/EfTurso/blob/stable-net11/README.md#local-sqlite-files) on every pull request, with the same limits; where a file differs, the row says so. For the engine written in Rust see [Turso Database](#turso-database).

EfTurso reuses the query translation, type mapping and migrations SQL of `Microsoft.EntityFrameworkCore.Sqlite` (EF Core 11.0.x) and replaces only the connection layer. So its limits are the limits of the SQLite pipeline, plus the few things a network database changes. When a construct cannot be translated you get an exception that says so, never silently wrong SQL. One known case is translated and still gives wrong rows: [`float` constants](#float-constants).

This page is checked against the conformance suite: the official EF Core Northwind, update and translation test bases, run against Turso Cloud. Last full run on Turso Cloud: 28 December 2026 (`11.0.1-beta`), **3124 passed, 0 failed, 11 not executed** (skipped, see [Tests that are not run](#tests-that-are-not-run)).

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
| Joins, `GroupJoin`, `SelectMany` over a navigation | Supported | 140 join tests. |
| `FullJoin`, `MaxBy` and `MinBy` (new in EF Core 11) | Supported | Also with a `decimal` key, compared as a double. |
| `Hour`, `Minute` and `Second` of a `TimeOnly` (new in EF Core 11) | Supported | |
| Other members of `TimeOnly` (`Millisecond`, `AddHours`, `IsBetween`, `FromDateTime`, ...), an element of a `byte[]` by position | **Unsupported** | `The LINQ expression '...' could not be translated.` 16 tests pin this. |
| Set operations (`Union`, `Concat`, `Intersect`, `Except`) | Supported | Not inside a collection projection, see below. |
| Raw SQL (`FromSql`, `ExecuteSql`) | Supported | Named parameters (`@name`, `:name`, `$name`) only; positional `?` is rejected. |
| `Regex.IsMatch` | **Partial** | Works on Turso Cloud, which runs the pattern with PCRE2: the usual syntax gives the same results as .NET, but `\uXXXX` and `\p{IsGreek}` are refused, an emoji counts as one character, and a NULL text gives `false`. A local `sqld` has no such function and answers `no such function: REGEXP`: there use `EF.Functions.Like` or `EF.Functions.Glob`, or filter after `AsEnumerable()`. A local file uses the regular expressions of .NET, and a NULL text gives `false` too. |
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
| The same aggregates over `decimal` | **Partial** | Evaluated as doubles (`CAST(x AS REAL)`), about 15 significant digits. Exact on a local file with `UseExactDecimals()`. See [Types](#types). |
| `string.Join` and `string.Concat` over a group | Supported | With an `OrderBy` inside the group the values are read and joined on the client, because the SQL parser of `sqld` refuses `group_concat(... ORDER BY ...)`. So it works in the final `Select`, and in a `Where` it fails with `could not be translated`. |
| `GroupBy` with the first row of each group, then other operators | Supported | |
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
| A transaction that reads and then writes, with another writer in between | **Partial** | The write is refused with `SQLITE_BUSY`. `EnableRetryOnFailure` runs the transaction again, and `BeginImmediateTransaction()` takes the lock first (README, "Transactions that read and then write"). |
| Automatic retry of transient failures | Supported | Opt-in with `EnableRetryOnFailure`; see the README. |

## Migrations

| Area | Status | Notes |
| --- | --- | --- |
| `Database.Migrate()` / `MigrateAsync()`, `dotnet ef migrations`, `dotnet ef database update` | Supported | Design-time services included. |
| `dotnet ef database update <name> --add` | **Partial** | Works for the first migration. With EF Core 11.0.1 the next ones create every table again and fail with `table "..." already exists`, with the Sqlite provider of EF Core too (README, "Migration commands"). |
| `--connection` and `migrations remove --offline` | Supported | With a Turso connection string. `database drop` is refused, as `EnsureDeleted` is. |
| `dotnet ef dbcontext scaffold` (database first) | Supported | Tables, views, keys, foreign keys, indexes, defaults, collations and `AUTOINCREMENT`, with the CLR types the Sqlite provider chooses. Not for a table with an index on an expression or a vector index: the command stops and names it (README, "Starting from an existing database"). |
| Migration lock | Supported | One migrator at a time, with a configurable timeout (README, "Migration lock"). |
| Operations SQLite cannot do in place (changing a column, dropping a column, adding a foreign key to an existing table) | Supported | EF rebuilds the table; checked against a real server, including that a failure half way is rolled back. |
| `EnsureCreated`, `EnsureDeleted` | **Partial** | `EnsureCreated` works. `EnsureDeleted` and `Database.Delete()` throw: delete a Turso Cloud database from the dashboard or the CLI. |
| Sequences (`HasSequence`, `UseHiLo`) and database schemas | Not available | SQLite has neither. |

## Types

| CLR type | Storage | Notes |
| --- | --- | --- |
| `bool`, `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, enums | INTEGER | |
| `ulong` | INTEGER | Values above `long.MaxValue` are stored as their two's complement. |
| `double` | REAL | `NaN` and the infinities are stored as NULL, as SQLite does. |
| `float` | REAL | As `double`. **Partial** for queries: a comparison with a constant can give wrong rows, see [`float` and `Half` constants](#float-and-half-constants). |
| `Half` | REAL | Entity properties, ADO.NET parameters and `GetFieldValue<Half>`. `NaN` and the infinities are stored as NULL. **Partial** for queries, with the same limit as `float`. |
| `decimal` | TEXT | Stored and read exactly, without the zeros at the end (`10.0` for `10m` and `10.00m`). `==`, `Distinct` and `GroupBy` over stored values are exact. **Partial** for queries: arithmetic, comparisons, ordering, `%` and aggregates are done as doubles (about 15 significant digits). On a local file of either engine `UseExactDecimals()` makes them exact, with 28 digits; a server refuses it. See the README, "Decimal precision". |
| `float[]` with the column type `F32_BLOB(n)` | BLOB | A vector, 4 bytes for each value. The number of values is checked before it is sent. `EF.Functions.VectorDistanceCosine` and `VectorDistanceL2` on libSQL and Turso Database, `VectorDistanceDot` only with `EfTurso.Database`. A SQLite file stores vectors but has no distances. Other vector types (`F64_BLOB`, `F8_BLOB`, ...) are **unsupported**. See the README, "Vectors". |
| `string`, `char` | TEXT | |
| `Guid` | TEXT | Upper case. `Guid Format=Blob` in the connection string is for ADO.NET only; with EF Core use `HasConversion<byte[]>()`. |
| `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` | TEXT | ISO formats of the Sqlite provider. `DateTime Format` and `DateTime Kind` in the connection string are for ADO.NET only. |
| `byte[]` | BLOB | |
| Any other CLR type | Not available | `The parameter value type '...' is not supported by the Turso provider.` Use a value converter. |

### `float` and `Half` constants

SQLite has no single precision type: `SaveChanges` stores `0.1f` as the double `0.10000000149011612`. EF Core writes a `float` constant with the digits of a float, `0.1`, which is another double. The two are not equal, and no error tells you:

```csharp
context.Samples.Where(s => s.Value == 0.1f)                // wrong: finds no row
context.Samples.Where(s => s.Value == value)               // right: a variable is sent as a parameter
context.Samples.Where(s => s.Value == EF.Parameter(0.1f))  // right
```

- `!=`, `<=`, `>` and an inline list (`new[] { 0.1f, 0.3f }.Contains(s.Value)`) are affected too. Constants that are exact in binary, such as `0.5f`, are not.
- `Half` behaves in the same way: `(Half)0.1` is stored as `0.0999755859375` and written as `0.099975586`.
- `HasData` and `HasDefaultValue` store the constant, `0.1`. For those rows it is the other way round: the constant finds them, the variable does not.
- A `double` property has none of this. For a `float` or a `Half`, compare with a range instead of `==` when the rows may come from both ways.

This is how the Sqlite provider of EF Core behaves, in versions 10 and 11 (`Half` properties only exist in 11). [dotnet/efcore#39758](https://github.com/dotnet/efcore/issues/39758) reports the same difference for JSON columns.

## Turso Database

`EfTurso.Database` on a local file of Turso Database, engine version 0.8.3 (README, "Turso Database"). The conformance suite of this page runs on it on every pull request, with the limits above and these differences:

| Area | Status | Notes |
| --- | --- | --- |
| `LIMIT @p` in a subquery that runs once per row | Supported in LINQ | The engine returns nothing from the second row on, **without an error**. LINQ queries are written as `LIMIT (SELECT @p)`: do the same in your own SQL. |
| `GROUP BY` whose `HAVING` has a subquery | Supported in LINQ | The engine can lose groups, **without an error**, when the key is used only inside subqueries. LINQ queries add a condition that is always true; in your own SQL add `(key IS NULL OR key IS NOT NULL)` to the `HAVING`. |
| An aggregate of the outer query inside a subquery | **Unsupported** | `misuse of aggregate function`. 1 conformance test pins this. Works in 0.9.0-pre.10. |
| `FullJoin` in LINQ, `FULL JOIN` in your own SQL | **Partial** | Can fail with "requires an equality condition" although it has one, when the second table has an index on the column of the join, which is the case of a foreign key. 5 tests pin this. Works in 0.9.0-pre.10. |
| Names of tables | **Partial** | Kept in lower case, also in the classes that `dotnet ef dbcontext scaffold` generates. The migration history is found all the same. |
| Foreign keys | Supported | The engine leaves them off: the provider turns them on for every local connection and for every request or transaction that can write on a server, unless the connection string has `Foreign Keys=False`. `UseTurso` does it only with a `turso://` address or with `Foreign Keys=True`. |
| `Mode=ReadOnly` | Supported | It is `PRAGMA query_only`: a write fails with `SQLITE_ERROR`, and SQL can turn it off again. |
| `Regex.IsMatch` | Supported | With the regular expressions of the engine. |
| Functions, aggregates and collations in C# | **Partial** | One function for each name. The names of the engine are refused. A collation works in queries, not in a table or an index. The error of a function rolls the open transaction back. |
| On a server | **Partial** | An opt-in beta on Turso Cloud. The full conformance suite passes on engine 0.9.0-pre.10 behind a test server of this repository. On Turso Cloud only the .NET 10 packages were tested, on 29 December 2026, with the client tests and a reduced EF Core suite (756 and 69 tests). |

## ADO.NET (`EfTurso.Client`, `EfTurso.Data` and `EfTurso.Database.Data`)

| Area | Status | Notes |
| --- | --- | --- |
| Text commands, parameters by name, readers, batches (`DbBatch`) | Supported | |
| `CreateFunction`, `CreateAggregate`, `CreateCollation` | **Local files only** | A server cannot call the code of the application: `NotSupportedException`. Differences on a Turso Database file above. |
| Reading rows while they arrive (`Streaming=true`) | Supported | Off by default. No effect on a local file. Only for a `SELECT` outside a transaction; Turso Cloud interrupts a result nobody reads for about 10 seconds or more (README, "Reading large results"). The columns are described as `object`. |
| `CommandBehavior.SchemaOnly` | Supported | The statement is described and not run. Not for a `DbBatch`, which throws a `NotSupportedException`. |
| `GetColumnSchema`, `GetSchemaTable`, `DataTable.Load` | Supported | Name, position, CLR type and declared type. Keys, nullability and base table are unknown: the server does not report them, so `CommandBehavior.KeyInfo` has no effect. |
| `GetSchema`, `GetSchemaAsync` | Supported | `Tables`, `Columns`, `Indexes`, `IndexColumns`, `ForeignKeys`, `MetaDataCollections` and `ReservedWords`. Limits in the README, "Using the ADO.NET provider directly". |
| Other `CommandType` values (`StoredProcedure`, `TableDirect`) | Not available | Only `CommandType.Text`. |
| `ChangeDatabase` | Not available | One database per connection string. |
| Positional `?` parameters | Not available | Use `@name`, `:name` or `$name`. |
| `DbType` and `Size` of a parameter | No effect | The value is stored according to its .NET type and never cut. |

## Tests that are not run

The Turso Cloud run of 28 December 2026 reports 11 tests as "not executed". Each is skipped with the number of an issue of `dotnet/efcore`. Nobody knows whether these queries would work on Turso, because they are never executed; the cases below are not claimed to be supported.

| Test | Skipped because | Skipped by |
| --- | --- | --- |
| `GroupBy_aggregate_from_multiple_query_in_same_projection`, `..._3` | [dotnet/efcore#27130](https://github.com/dotnet/efcore/issues/27130): simplifying `Count(*)` with several `GroupBy` can give a wrong result | EF Core test base |
| `GroupBy_aggregate_left_join_GroupBy_aggregate_left_join` | [dotnet/efcore#27480](https://github.com/dotnet/efcore/issues/27480): `GroupBy` with `DefaultIfEmpty` over a subquery turns its left joins into inner joins | EF Core test base |
| `GroupBy_with_group_key_being_navigation_with_complex_projection` | [dotnet/efcore#29014](https://github.com/dotnet/efcore/issues/29014): expanding navigations on a grouping key | EF Core test base |
| `Delete_GroupBy_Where_Select` | [dotnet/efcore#28525](https://github.com/dotnet/efcore/issues/28525): bulk delete on the result of `First` in a projection | EF Core test base |
| `Delete_GroupBy_Where_Select_2`, `Update_Where_GroupBy_First_set_constant_2` | [dotnet/efcore#26753](https://github.com/dotnet/efcore/issues/26753): property binding on the entity returned by `grouping.First` | EF Core test base |
| `Join_with_key_selectors_being_nested_anonymous_objects`, `GroupJoin_aggregate_nested_anonymous_key_selectors` | [dotnet/efcore#35028](https://github.com/dotnet/efcore/issues/35028): invalid SQL for a join on nested anonymous keys. The issue is closed, but EF Core 11.0.1 still skips the tests | EF Core test base |
| `Update_with_cross_join_left_join_set_constant`, `Update_with_two_inner_joins` | [dotnet/efcore#28886](https://github.com/dotnet/efcore/issues/28886): SQLite generates invalid SQL when the predicate of a left join uses a column of the table being updated | this repository, as the Sqlite provider's own tests do |

All but the last two are skipped inside EF Core's own test assemblies (the numbers are in `Microsoft.EntityFrameworkCore.Specification.Tests`), so they are bugs of EF Core and not limits of EfTurso. I did not run another provider to check that it skips them too.

## Keeping this page in step with the tests

The Unsupported rows come from the overrides in `test/EfTurso.FunctionalTests/Query/` and `BulkUpdates/` that use `UnsupportedQueryAssert` (and `AssertApplyNotSupported` for bulk updates). If you add, remove or change one of them, or a full Turso Cloud run changes its totals, update the rows and the numbers here in the same pull request.
