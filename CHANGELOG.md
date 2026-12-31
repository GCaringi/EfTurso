# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project
adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- Vector functions on a SQLite file (#283): `vector`, `vector32`, `vector_extract`, `vector_distance_cos` and `vector_distance_l2`, with the bytes and the results of libSQL. `EF.Functions.VectorDistanceCosine` and `VectorDistanceL2` work there too, so an application with vectors can run its tests without a server. There is no index: every row is read.
- Vectors (#281): a `float[]` property with the column type `F32_BLOB(n)`, and the distances `EF.Functions.VectorDistanceCosine` and `VectorDistanceL2` in LINQ, on libSQL and Turso Database. `VectorDistanceDot` is only in `EfTurso.Database`, because libSQL does not have it. A vector with the wrong number of values is refused before it is sent, and a row without a vector no longer stops the query, as it does in SQL. Migrations, compiled models and `dotnet ef dbcontext scaffold` know the type: scaffolding gives a `float[]`, where it gave a `byte[]`. See "Vectors" in the README.
- `UseExactDecimals()` (#280): on a local file of SQLite or Turso Database, queries compute `decimal` values in C#, with up to 28 digits, instead of as doubles with about 15. It covers arithmetic, comparisons, `OrderBy`, `Sum`, `Average`, `Min` and `Max`. Off by default, and refused on a server, which cannot call the code of the application. See "Decimal precision" in the README.
- Functions, aggregates and collations written in C# (#279), on a local file of SQLite or Turso Database: `TursoConnection.CreateFunction`, `CreateAggregate` and `CreateCollation`. They stay when the connection is closed and opened again, and what they throw is the `InnerException` of a `TursoException`. On a server, which cannot call the code of the application, they throw a `NotSupportedException`. See "Functions written in C#" in the README, with an example for EF Core.
- Options of the connection string (#278): `Mode` for a local file (`ReadOnly` and `ReadWrite` need a file that exists), `Default Timeout`, `Foreign Keys`, and for a database that already has its own formats `Guid Format`, `DateTime Format` and `DateTime Kind`. The defaults keep the behavior of before. An option that does not apply is refused, and EF Core refuses the three formats, because its SQL would not match the values. The spaces in a key do not matter any more. See "Connection string" in the README.
- `TursoConnection.GetSchema` and `GetSchemaAsync` (#277), for the tools that read a database through ADO.NET: tables, columns, indexes with their columns, and foreign keys. Each collection is one request, and the tables of the engine are left out. See "Using the ADO.NET provider directly" in the README.
- Typed ADO.NET members, with the shape of `Microsoft.Data.Sqlite` (#276): `CreateCommand`, `BeginTransaction`, `ExecuteReader`, `CreateParameter`, `Parameters` and `Transaction` use the types of the provider, asynchronous versions included, and so do the indexers of `TursoParameterCollection`. New constructors: `TursoCommand` with text, connection and transaction, `TursoParameter` with a name and a value or a type. `TursoDataReader` has `GetDateTimeOffset` and `GetTimeSpan`.
- Two packages for Turso Database, the engine of Turso written in Rust (#272): `EfTurso.Database`, with `UseTursoDatabase("Data Source=app.db")`, and `EfTurso.Database.Data`, with `TursoDatabaseDataSource`, for ADO.NET alone. Experimental. They can be used next to `EfTurso` in one application. See "Turso Database" in the README.
- `turso://` addresses, the ones of the Turso Database databases of Turso Cloud, are accepted in `Server` like `libsql://` (#269). They were refused with "Unsupported scheme".
- Local SQLite files (#271): `UseTurso("Data Source=app.db")` works on a file inside the application, without a server, with `EnsureCreated`, `EnsureDeleted`, `Migrate`, scaffolding and `Regex.IsMatch`. For ADO.NET alone, `TursoSqliteDataSource` of the new package `EfTurso.Data`. See "Local SQLite files" in the README.
- `TursoConnectionStringBuilder.DataSource` (#271), the path of a local file.
- `TursoException` (#270), the base type of `HranaException`: the error of a database wherever it is, with the SQLite code in `SqliteCode`. `HranaException` stays the error of a server, so a `catch` written for it works as before.

### Changed
- The client knows which engine a server runs, from `UseTurso` or `UseTursoDatabase` (#330). libSQL never gets `PRAGMA foreign_keys=ON`, which it does not need: only Turso Database does. **`UseTurso`, or a `TursoConnection` alone, with an `https://` address of a server that runs Turso Database does not turn the foreign keys on there**: use `EfTurso.Database`, or write `Foreign Keys=True` in the connection string. `turso://` addresses are recognized.
- `TursoConnectionStringBuilder.ForeignKeys = true` writes `Foreign Keys=true` instead of leaving the key out (#330).
- **Breaking for existing data:** a `decimal` is stored in one form, the one of `Microsoft.Data.Sqlite`: `10m` and `10.00m` are both `10.0`, `1.50m` is `1.5` (#322). See the entry under "Fixed" for the reason. No digit is lost, but the zeros at the end do not come back. Values stored by an earlier version keep the old form, and `==` can stop finding them. Convert each `decimal` column once, for example in a migration with `migrationBuilder.Sql`:

  ```sql
  UPDATE "Products" SET "Price" = CASE
      WHEN "Price" NOT LIKE '%.%' THEN "Price" || '.0'
      WHEN rtrim("Price", '0') LIKE '%.' THEN rtrim("Price", '0') || '0'
      ELSE rtrim("Price", '0') END
  WHERE typeof("Price") = 'text';
  ```
- Reading a BLOB of 16 bytes as a `Guid` still fails with a `FormatException`, but the message now names `Guid Format=Blob` (#278).
- `TursoCommand.Transaction` is a `TursoTransaction` (#276). Code that assigns a variable declared as `DbTransaction` to it needs a cast or `var`, and so does code that keeps the task of `ExecuteReaderAsync` as `Task<DbDataReader>`. A transaction of another provider is refused when it is assigned, not when the command runs. Code that only uses `DbConnection` and `DbCommand` does not change.
- The `DbType` of a new `TursoParameter` is `String`, as after `ResetDbType`, instead of `AnsiString` (#276). It still has no effect on the value.
- `SaveChanges` with several rows is one request to the server instead of three, when the rows fit in one batch (#275). The server checks that each statement changed its row, then commits. EF Core opens no transaction for such a save, as for a single row, so its log has no `BEGIN` and `COMMIT`, and an error of the `COMMIT` is a `DbUpdateException`. Nothing changes with `EnableRetryOnFailure`, with a transaction or command interceptor, inside a transaction of the application, and with `AutoTransactionBehavior.Always`, which turns this off.
- The end of a transaction on a server takes one request less (#274): `COMMIT` and `ROLLBACK` close the stream in the same request, so a `SaveChanges` that needs a separate `COMMIT` sends one request less. A `COMMIT` that the server refuses, for example because of a deferred foreign key, now ends the transaction: nothing is saved and it has to run again from the start. Before, the application could correct the data and commit again.
- `Data Source` in a connection string is a local file, unless its value is the address of a server (#271). A path there failed before with "not a valid absolute URL". `Data Source` with an address still works, but `Server` and a file together are refused.
- **Breaking:** the package `EfTurso.Data` is now `EfTurso.Client` (#270), and so is the namespace of `TursoConnection`, `TursoCommand`, `HranaException` and its other public types. Replace `using EfTurso.Data;` with `using EfTurso.Client;`, and a direct reference to the package `EfTurso.Data` with `EfTurso.Client`. `EfTurso` brings the new package with it. The name `EfTurso.Data` is now the package for local files (#271). Code that only calls `UseTurso` does not change.

### Fixed
- Reads no longer slow each other down on a Turso Database of Turso Cloud (#327). There, `PRAGMA foreign_keys` at times makes the next request take about 600 ms instead of 40, and the provider sent it every time. Now a request that only reads goes without it. Foreign keys are still enforced for every write, and the first request after a write can still be slow.
- `==`, `!=`, `Contains`, `Distinct` and `GroupBy` over `decimal` give the right rows (#322). The values are compared as texts, and the same number could be stored as `10`, `10.0` or `10.00`: `p.Price == 10m` did not find a price saved as `10m`, without an error. For existing data see "Changed".
- `TursoConnection.ServerVersion` can be read for the first time inside a transaction (#314). It failed with an `InvalidOperationException`, unless it had been read before the transaction began.
- A connection whose transaction could not be rolled back by `Dispose`, for example because the server did not answer, can be used again (#274). Its next commands failed with "The transaction stream was lost after a failed request".
- Foreign keys are enforced on a server that runs Turso Database (#269). The engine leaves them off, so a row that referred to nothing was saved without an error and `ON DELETE CASCADE` did nothing. The provider now sends `PRAGMA foreign_keys=ON` at the head of the request that opens a stream, only to that engine (#330): no extra round trip, and nothing changes on libSQL, which already enforces them. A `PRAGMA foreign_keys=OFF` of the application still works for the rest of its stream.
- `EnsureCreated` creates the tables in an empty database of that engine (#269). It took the internal tables of the engine for tables of the application and did nothing.

## [11.0.1-beta] - 2026-12-28

The first public beta for .NET 11 and EF Core 11. It has all the changes of 10.0.1-beta, listed here in short; the details are in [10.0.1-beta](https://github.com/GCaringi/EfTurso/releases/tag/v10.0.1-beta).

### Only in this line
- `System.Half` entity properties (#167): EF Core 11 maps them on SQLite, but `SaveChanges` and queries failed on Turso. In a query compare them with a variable, not with a constant ([types table](https://github.com/GCaringi/EfTurso/blob/v11.0.1-beta/docs/COMPATIBILITY.md#types)).
- `string.Join` and `string.Concat` over an ordered group work on EF Core 11 (#165). They were sent as `group_concat(... ORDER BY ...)`, which the SQL parser of the server refuses. The values are now read in order and joined on the client, as on EF Core 10.
- README, "Migration commands" (#166): what the new options of `dotnet ef` in EF Core 11 do with Turso, how the token is kept out of the output, the upgrade from EF Core 10, and a bug of `database update --add` in EF Core 11.0.1 with the way out.
- Tests: the new migration commands run against a real server (#166), and so do the official EF Core suites for joins, aggregates and the translations of strings, `TimeOnly` and `byte[]` (#165).

### Added
- `BeginImmediateTransaction()` on `Database` and on `TursoConnection`, for a transaction that reads and then writes (#245). This is a breaking change only for custom implementations of `ITursoRelationalConnection`, which have to add the two methods.
- Tracing with the `ActivitySource` named `EfTurso` (#130).
- `Streaming=true` in the connection string, to read a large result while it arrives (#145).
- `dotnet ef dbcontext scaffold` works with a Turso connection string (#152).
- Scripts with several statements run with `ExecuteNonQuery` and `ExecuteSqlRaw` (#153).
- `EfTurso.Data` is compatible with trimming and NativeAOT (#154).
- `GetColumnSchema` and `GetSchemaTable` (#158), and `System.Half` values in ADO.NET (#167).

### Fixed
- Ordering by a `decimal` works (#243).
- `ExecuteReader(CommandBehavior.SchemaOnly)` no longer runs the statement (#158).
- `CloseAsync` and `DisposeAsync` no longer block a thread (#146).
- `GetFieldType` and `GetFieldValue<T>` for columns without rows or without a type, and for nullable enums (#154, #158).

### Changed
- A transaction refused because another connection writes (`SQLITE_BUSY`) is transient, so `EnableRetryOnFailure` runs it again (#245).
- Less memory and time to send commands and to read results (#15, #23), and compressed responses (#150).

## [10.0.1-beta] - 2026-12-28

The first public beta. The repository is public since this version.

### Added
- `Database.BeginImmediateTransaction()` and `TursoConnection.BeginImmediateTransaction()`, with their `Async` versions (#245): a transaction that takes the write lock at once, for one that reads and then writes what depends on it. `BeginTransaction` works as before. This is a breaking change only for custom implementations of `ITursoRelationalConnection`, which have to add the two methods.
- Tracing (#130): a span for each request to the server, from the `ActivitySource` named `EfTurso`, with the kind of request, the number of statements and the error code of the server, which can arrive with HTTP 200. The SQL text, the values, the token and the error messages are never recorded. See "Tracing" in the README.
- `Streaming=true` in the connection string (#145): the rows of a query are read from the server while the application reads them, so the memory used does not grow with the result and `MaxResponseSize` limits a single row. Off by default, because Turso Cloud interrupts a result nobody reads for about 10 seconds or more; see "Reading large results" in the README for this and the other limits.
- `TursoDataReader.GetColumnSchema` and `GetSchemaTable` (#158), so that `DataTable.Load` and the tools that inspect a result work.
- `dotnet ef dbcontext scaffold` works with a Turso connection string (#152). It failed with "Connection string keyword 'server' is not supported". The generated context calls `UseTurso`, and collations and `AUTOINCREMENT` keys are kept.
- Scripts, SQL texts with several statements, run with `ExecuteNonQuery` and with `ExecuteSqlRaw` of EF Core (#153), for example the output of `dotnet ef migrations script`. They failed with "SQL string contains more than one statement". The command must have no parameters, and the result is `-1`: the server does not report how many rows a script changes.
- `EfTurso.Data` declares itself compatible with trimming and NativeAOT (#154): an application that uses the ADO.NET layer without EF Core can be published with `PublishAot` or `PublishTrimmed` and no warnings from this package. Every pull request publishes a native executable and runs it against sqld. The `EfTurso` package is not covered: EF Core itself does not fully support NativeAOT.
- `System.Half` values in ADO.NET (#167): as command parameters, stored as `REAL` like `float` (`NaN` and the infinities as NULL), and with `GetFieldValue<Half>`. A parameter of this type was refused with "The parameter value type 'System.Half' is not supported".

### Fixed
- Ordering by a `decimal` works (#243): `OrderBy`, `ThenBy` and the first rows of each group. It failed on the server with "no such collation sequence: EF_DECIMAL". The values are compared as doubles, so two that differ only after about 15 significant digits come in no particular order.
- `ExecuteReader(CommandBehavior.SchemaOnly)` no longer runs the statement (#158): a `DELETE` was applied, and a query sent all its rows. The server now only describes it. A `TursoBatch` refuses this behavior.
- `TursoDataReader.GetFieldType` uses the declared type of the column when the result has no rows (#158), for example `string` for `VARCHAR(20)`. It returned `object`.
- `TursoDataReader.GetFieldType` returns `object`, and no longer `DBNull`, for a column without a declared type whose first value is NULL (#154).
- `TursoDataReader.GetFieldValue<T>` reads nullable enums (`GetFieldValue<MyEnum?>`), which threw an `InvalidCastException` (#154).
- `TursoConnection.CloseAsync` and `DisposeAsync` no longer block a thread (#146). When a transaction was left open they ask the server to close its stream, and they waited for the answer synchronously, for up to 2 seconds with a slow or unreachable server. The request is now awaited, with the same limit. `await using` and the asynchronous methods of EF Core use them, so nothing changes in your code. `Close` and `Dispose` behave as before.
- Internal: clearing the stream before a retry waits for a request that is still running on the same connection (#147). The answer of that request could bring back the stream just cleared. No such case is known: a retry normally starts after the failed request has ended.

### Changed
- A transaction refused because another connection writes (`SQLITE_BUSY`) is transient (#245): `HranaException.IsTransient` is `true`, and `EnableRetryOnFailure` runs again a transaction that is inside the execution strategy. Without the strategy the exception reaches the application as before. The README explains when it happens and what to do.
- Reading results costs less memory and time (#15): the answer of the server is parsed once, from the bytes received, instead of twice from a copy as text, and the values are decoded without a temporary text for each one. Measured without a network, on 10,000 rows of 10 columns (3.6 MB): 4.4 MB allocated instead of 25.7, and 12 ms instead of 27. The values and the errors are the same, and `MaxResponseSize` works as before.
- Sending commands costs less memory and time (#23): the request is written straight to the bytes that are sent, instead of going through a tree of JSON objects and a text. Measured without a network, a batch of 1,000 commands with 5 parameters allocates 2.4 MB instead of 11.1, and a command with a BLOB of 1 MB 1.3 MB instead of 10.7. The server receives the same requests, byte for byte.
- Responses travel compressed (#150): the client of the provider now asks for it, and Turso Cloud answers with gzip. A result of 1,000 rows and 5 columns went from 183 to 24 KB on the network. `MaxResponseSize` still limits the decompressed size. With your own `HttpClient` nothing changes: set `AutomaticDecompression` on its handler to have it. An answer that cannot be decompressed is a `HranaException`, like any other malformed answer.

### Documentation
- The README inside the packages is plain Markdown with an absolute address for the logo, because nuget.org shows HTML as text and does not load relative images (#82).
- README (#82): an ASP.NET Core example, the `float` comparison among the known limits, all the cases in which `HranaException.IsTransient` is `true`, and links and a logo that also work on the NuGet page.
- Compatibility page: `Regex.IsMatch` in a query works on Turso Cloud and not on a local `sqld`, and where the patterns differ from .NET (#247).
- Compatibility page: comparing a `float` property with a constant can give wrong rows without an error, and what to write instead (#221). It is a limit of the Sqlite provider of EF Core.

### Tests
- The test of the command timeout over the two requests of a script has more room for a slow machine: it failed once in CI (#82).
- The streaming test of the cloud gate no longer fails with "database is locked" when other tests write to the same database, and a new test pins that limit of a transaction that reads before it writes (#245).
- `UnitTest1.cs` is split into one file per test class, and the tests no longer block on async calls where they can await them (#147).
- A test that hangs no longer keeps the CI job busy for 6 hours without saying which one it is (#212): the run stops after 3 minutes without progress, names the test and uploads a dump. The test of `Cancel()` on a synchronous command waits for the command to reach the server instead of waiting 300 milliseconds: when the command started later than that, the test never ended.

## [11.0.1-alpha] - 2026-12-17

The same changes as 10.0.1-alpha, with no change made only for this line. The details are in [10.0.1-alpha](https://github.com/GCaringi/EfTurso/releases/tag/v10.0.1-alpha).

### Changed
- Requests go to the Hrana 3 endpoint, `/v3/pipeline`, instead of `/v2/pipeline`, with no fallback (#161).

### Fixed
- A transaction that the server no longer has open is detected at once (#149). The statements after an `INSERT OR ROLLBACK` that found a conflict were saved outside the transaction without any error.
- The requests of a transaction go to the address the server asks for with `base_url` (#144).

## [10.0.1-alpha] - 2026-12-17

### Changed
- Requests go to the Hrana 3 endpoint, `/v3/pipeline`, instead of `/v2/pipeline` (#161). Requests and answers have the same shape, so applications see no difference. There is no fallback: a server that only has `/v2/pipeline`, such as the sync server built into the Turso CLI, answers with HTTP 404. `sqld` serves both.

### Tests
- The migration lock tests no longer leave a wait for the lock running after they end. It could take the lock from the next test, which then failed from time to time.

### Fixed
- The requests of a transaction go to the address the server asks for (#144). A Hrana server can answer with a `base_url`, for example to keep a transaction on one instance behind a load balancer; it was ignored, so the next request could reach an instance that did not know the transaction. The address is used until the stream is closed and must follow the rules of `Server`: `https`, or `http` for a loopback host if the connection uses `http` too. Otherwise the transaction stops with a `HranaException` and nothing is sent there. A local `sqld` with `SQLD_HTTP_SELF_URL` set to an `http` address that is not loopback, which used to work, is refused for this reason.
- A transaction that the server no longer has open is detected at once, also when its stream is still alive (#149). It happens when a statement makes SQLite roll back the whole transaction, such as an `INSERT OR ROLLBACK` that finds a conflict: the statements after it ran in autocommit mode and were saved, with no error, and a rollback could not undo them. Every request of a transaction now ends with a Hrana `get_autocommit`, in the same HTTP call, so there is no extra round trip. If the server does not confirm that the transaction is open, the provider reports the error of the statement, or a `HranaException` when no statement failed, and sends nothing more until the transaction is rolled back or disposed. A transaction ended with SQL text other than `COMMIT` or `ROLLBACK` (`END`, `COMMIT TRANSACTION`) is reported as lost too: use `Commit` and `Rollback`.

### Documentation
- README: the install command names the version instead of using `--prerelease` (#164). That option takes the highest version, so once the `11.x` packages are published it fails on .NET 10 with `NU1202`.

## [11.0.0-alpha.1] - 2026-12-17

The first version for .NET 11 and EF Core 11. It also contains everything in [10.0.0-alpha.1](https://github.com/GCaringi/EfTurso/releases/tag/v10.0.0-alpha.1).

### Documentation
- README: the install command names the version instead of using `--prerelease` (#164). That option takes the highest version, so once the `11.x` packages are published it fails on .NET 10 with `NU1202`.
- README: how to write a seeding delegate that is safe to run again when `EnableRetryOnFailure` is on. On EF Core 11 this covers `EnsureCreated` as well as `Migrate`.

### Changed
- **Breaking (11.x): .NET 11 and EF Core 11 are required** (#164). `EfTurso` and `EfTurso.Data` 11.x target `net11.0`, and `EfTurso` depends on EF Core `[11.0.1, 11.1.0)`. Applications on .NET 10 stay on the 10.x packages, which continue to be developed. The explicit dependency on `SQLitePCLRaw.lib.e_sqlite3` is gone: EF Core 11 brings a native SQLite without the vulnerability it was there for.

## [10.0.0-alpha.1] - 2026-12-17

### Documentation
- README and compatibility page: the limits of Turso Cloud on a transaction, as documented by Turso and as measured (#162). A transaction that sends no request for more than 10 seconds is rolled back; the limit of 5 seconds for a whole transaction was not enforced, not even with another writer waiting.
- README: how to write a seeding delegate that is safe to run again when `EnableRetryOnFailure` is on, and how to use `EnsureCreated` with seeding and retries on EF Core 10.

### Tests
- Cloud tests prove that a transaction stays one transaction across separate requests, also after statements that return rows, and that a rollback undoes every `SaveChanges` of a user transaction (#148). The code comments that said the baton was unreliable on Turso Cloud are corrected.

### Fixed
- BLOB parameters of any content work (#182). A `byte[]` whose base64 contains a `+` was refused by the server with HTTP 400, "JSON parse error: invalid type: string", which is the case for most real values (images, files, about 3 out of 10 values of 16 bytes). The request is now written without escaping that character. Requests with texts outside ASCII are also smaller.
- `SaveChanges` on a table mapped with `UseSqlReturningClause(false)` works (#143). EF Core writes two statements for each row of such a table, and the server refused them with "SQL string contains more than one statement".
- A transaction that Turso Cloud rolled back because it was idle for more than 10 seconds is now a transient failure (#162): `HranaException.IsTransient` is `true` and `EnableRetryOnFailure` runs the transaction again from the start. It used to fail at the first attempt, although the server asks to retry. This applies only to a transaction that was open, whose stream the server answers with `SQLITE_BUSY` and closes, or with HTTP 404; the same code or status in any other case is still permanent.
- Decimals computed by a query (`Sum`, `Average`, `Min`, `Max`, arithmetic) no longer get extra digits when the application runs on .NET 11 (#163). The server returns them as doubles, and .NET 11 stopped rounding to 15 significant digits when it converts a `double` to `decimal`, so `1.23` would be read as `1.229999999999999982236431606`. `GetDecimal` and `GetFieldValue<decimal>` now do that rounding themselves where the runtime does not. Nothing changes on .NET 10, and `decimal` columns, stored as TEXT, were never affected.
- A transaction whose stream is closed by the server no longer goes on outside the transaction (#160). A response without a baton means that the stream, and its transaction, are gone; the next statement was sent on a new stream in autocommit mode, with no error, and a rollback could not undo it. The provider now throws a `HranaException` and sends nothing more until the transaction is rolled back or disposed.

### Changed
- `SaveChanges` sends up to 500 rows in one request instead of one request per row (#143). On Turso Cloud 1,000 inserts take about 0.25 seconds instead of 40. `UseTurso(..., o => o.MaxBatchSize(n))`, which had no effect until now, changes the number of rows, and `MaxBatchSize(1)` gives back one request per row. A request is also closed when its values reach 4 MiB. Consequences:
  - Logs and command interceptors see one command for the whole request.
  - All its rows run before EF Core checks for concurrency conflicts, so a constraint violated by a later row is reported instead of the conflict of an earlier one. With `AutoTransactionBehavior.Never` the rows after a conflict stay saved.
- From this version on, which comes after 0.0.7-alpha, the major version of the packages follows EF Core: `10.x` for .NET 10 and EF Core 10, `11.x` for .NET 11 and EF Core 11, developed on separate branches (#164). `global.json` keeps this line on the .NET 10 SDK.
- `EfTurso` depends on the exact version of `EfTurso.Data` it was built with, instead of that version or any newer one (#170). It uses internal members of `EfTurso.Data`, so another version could fail at runtime. A project that also references `EfTurso.Data` directly has to update the two packages together: NuGet reports a newer `EfTurso.Data` with the warning `NU1608`.
- The notes of a GitHub Release start with the `CHANGELOG.md` section of the version, with a Breaking changes call-out and the NuGet links, above the generated list of pull requests and compare link (#109). `.github/scripts/release-notes.sh` builds the first part, and the `Release` workflow stops before the cloud gate and before publishing when the tag has no section.

### Added
- The README is rewritten for someone who finds the project for the first time (#82): the Quick Start is now a complete program that compiles and runs (it was missing its entity classes), how to get a Turso database and token, the pre-release and Semantic Versioning status in the banner with a link to the compatibility page, "Known limits" and "Versioning" before the reference material, which moves under a new "Guide" heading. The test tiers and the branch flow are left to `CONTRIBUTING.md`.
- Public readiness for the first beta (#82): `SECURITY.md` (private vulnerability reporting, what to expect, scope), `CODE_OF_CONDUCT.md` (Contributor Covenant 2.1), a `Known limits` and a `Versioning` section in the README, links to both from `CONTRIBUTING.md`, and `.github/dependabot.yml` (NuGet and GitHub Actions, weekly, pull requests to `dev`; the EF Core version range is left to be raised by hand).
- A public LINQ / EF Core compatibility page, `docs/COMPATIBILITY.md` (#4): what is supported, partial, unsupported or not available, by area (querying, relationships, grouping and aggregates, bulk operations, saving changes and concurrency, migrations, types, ADO.NET). It is checked against the conformance suite (last full Turso Cloud run: 2243 passed, 0 failed, 9 not executed) and linked from the README. It also lists the 9 tests the Turso Cloud run does not execute, each with the `dotnet/efcore` issue that makes it skip.

## [0.0.7-alpha] - 2026-11-22

### Changed
- Transactions send one request less (#43): `BeginTransaction` no longer makes a round trip. The `BEGIN` travels at the head of the first request of the transaction, in the same HTTP call, and a transaction in which no statement runs sends no request at all (not to begin, commit, roll back or dispose it). Consequences: a problem with the server (unreachable, bad token) is reported by the first statement instead of by `BeginTransaction`, and if the request that carries the `BEGIN` fails on the network the next statement sends the `BEGIN` again. If that `BEGIN` is rejected by the server, the exception is thrown and the transaction is marked as lost, like a lost stream; the statement after it has already run outside a transaction, which only happens when the service itself is failing. Measured on Turso Cloud with the new benchmark of the cloud gate: an empty transaction 1.6 round trips → 0, a transaction with one `INSERT` 2.6 → 1.9. The `COMMIT` is not merged with the last statement: its result and its error must reach the caller before the commit is asked for.
- Code style cleanup (#44), with no change to how queries or commands behave:
  - `UseTurso(DbConnection)` throws `ArgumentNullException` for a `null` connection (it threw `NullReferenceException`), and the message for a connection that is not a `TursoConnection` is one text in one place, with the grammar fixed ("an EfTurso.Data.TursoConnection"). The three `UseTurso` overloads share one code path.
  - `TursoDatabaseCreator` and `TursoDesignTimeServices` are `sealed`.
  - `HranaHttpClient` disposal is thread safe (`Interlocked`), so two threads disposing a client cannot both close the stream.
  - Internal: named variables in the Julian date conversion (a port of SQLite's `date.c`), `using` instead of inline qualified names, explicit parentheses in `HranaException.IsTransient`, documented `TursoHistoryRepository` constructor, no redundant `RootNamespace`; the usings of the tests are sorted.
- The synchronous API (`ExecuteNonQuery`, `ExecuteReader`, `ExecuteScalar`, `Transaction.Commit`, `SaveChanges`, ...) now sends a real synchronous HTTP request (`HttpClient.Send`) instead of running the async code and waiting for it (#16). The calling thread still waits for the answer, but no thread-pool thread is blocked on a hidden async operation, so many concurrent synchronous calls no longer starve the thread pool, and a `SynchronizationContext` cannot deadlock them. The command timeout, cancellation and the response size limit behave as before. With an `HttpClient` you provide (`UseHttpClient`) the synchronous calls keep waiting on the async path, because your handlers may only implement `SendAsync`.

### Fixed
- Internal: the tests of the synchronous path (#16) no longer share the thread pool with the fake server they talk to, which made other tests (such as the `Dispose` timeout of #14) fail from time to time and could stall the suite; tests that count shared HTTP clients now count the ones of their own server URL. No change to the library's behavior.

## [0.0.6-alpha] - 2026-11-22

### Added
- An application can provide its own `HttpClient` (#121): `UseTurso(..., o => o.UseHttpClient(client))` or `o.UseHttpClient(() => factory.CreateClient("turso"))` for EF Core, and `new TursoConnection(connectionString, client)` or `TursoConnection.HttpClient` (while closed) for ADO.NET. It replaces the client the provider shares per server, so resilience handlers, logging, a proxy or a fake handler in tests apply to the requests. The provider never disposes it and leaves its handler, base address and `Timeout` alone; requests use an absolute URI built from `Server`. The token, `MaxResponseSize`, the command timeout, cancellation and the https rule still apply; `ConnectionLifetime` and `ConnectTimeout` do not (they belong to the handler).
- `TursoFactory` (`DbProviderFactory`, `TursoFactory.Instance`) and `TursoConnection.DbProviderFactory`, so `DbProviderFactories` and factory-based code can create the provider's connections, commands, parameters, connection string builders and batches (#35).
- `DbBatch` support: `TursoConnection.CreateBatch()`, `TursoBatch`, `TursoBatchCommand` and `TursoBatchCommandCollection` (#35). All the statements go to the server in **one request** (a Hrana `batch`, each step conditioned on the previous one succeeding), so the batch stops at the first failure and costs one round trip: the statements before the failed one have run, the ones after it have not, and the `HranaException` names the failed statement's index and carries the server code. A statement that does not parse fails the batch too, but whether the statements before it ran depends on the server (a local sqld rejects the whole batch first, Turso Cloud runs the earlier ones): use a transaction when that matters. `Timeout` and `Cancel()` apply to the batch as a whole. `ExecuteReader` returns one result set per statement that returns columns, so `TursoDataReader.NextResult()` now moves between result sets (#113).

### Changed
- `TursoDatabaseCreator` checks and reports properly (#37):
  - `Exists()` / `ExistsAsync()` run `SELECT 1` instead of always returning `true`. They return `false` only when the server answers 404 (no such database); a rejected token, an unreachable server or a timeout throw with the real cause, so `EnsureCreated` fails with a clear error instead of going on and failing later. `Database.CanConnect()` / `CanConnectAsync()` catch those and return `false`, so they now mean what they say.
  - `HasTablesAsync`, `CreateAsync`, `ExistsAsync` and `DeleteAsync` are implemented, so `EnsureCreatedAsync()` no longer falls back to blocking calls (see #16).
  - The table count is read with `Convert.ToInt64` (a missing value counts as 0) instead of a direct `(long)` cast that threw `InvalidCastException` for an `int` or `DBNull`; the query is a constant and the parameter object is built with named arguments.
- Command parameters fail clearly on bad input (#32). **Breaking for direct ADO.NET users:**
  - Only one prefix character (`@`, `:` or `$`) is removed from a `ParameterName`: `@@x` is the parameter `@x`, no longer `x` (it used to collapse and bind to another name).
  - A parameter without a name, which is what a positional `?` gives, throws an `InvalidOperationException` that names its index, before anything is sent. It used to send an empty name and fail on the server with an unrelated error. Positional parameters remain unsupported.
  - Assigning a connection of another provider to `TursoCommand.Connection` throws `ArgumentException` at once instead of `InvalidCastException` when the command runs.
  - The command reads its parameters through a typed list instead of casting every item.
- Hrana streams are closed on the server (#14). Every statement outside a transaction now ends its pipeline with a `close` request (same round trip), so the server frees the stream at once instead of keeping it until it expires; it used to leave one open per command, which counted against quota. A transaction still keeps its stream open from `BEGIN` to `COMMIT`/`ROLLBACK`, and disposing a connection (or the client) with a stream still open sends a best-effort `close` (2 seconds at most, failures ignored).
- The shared HTTP client no longer keeps tokens or stale DNS (#27):
  - One `HttpClient` per server instead of one per `(server, token)`: the bearer token is set on every request, so rotating tokens do not grow the static cache or keep old secrets in memory.
  - Pooled connections are recycled every 2 minutes (`SocketsHttpHandler.PooledConnectionLifetime`), so a DNS change such as a failover is picked up. New connection string key `ConnectionLifetime` (seconds, `0` = never) changes it.
  - Responses are read with a size limit, 64 MiB by default, instead of the 2 GB `HttpClient` default: a bigger body fails with a `HranaException` (not transient) instead of being buffered. New connection string key `MaxResponseSize` (bytes) changes it, and `TursoConnectionStringBuilder` has the matching `MaxResponseSize` and `ConnectionLifetime` properties. Error response bodies are limited too.
- Tests for migrations that rebuild a table with foreign keys (#6). SQLite cannot make some changes in place (such as a column becoming `NOT NULL`), so EF copies the table, with `PRAGMA foreign_keys` off. The new tests check, against a real server, that the rows and the foreign key survive, that foreign keys are on again afterwards, and that a rebuild that fails half way is rolled back. The provider itself sends no `PRAGMA` of its own.
- Resilience (#5): new connection string key `ConnectTimeout` (seconds, `0` or unset = no limit of its own) and `TursoConnectionStringBuilder.ConnectTimeout` bound how long opening a connection may take; the failure is a timeout, which the retrying strategy retries. The README now has a "Retries on transient failures" section: how to enable and configure the strategy, which errors are retried and which never, how to wrap your own transaction so a retry re-runs it as a whole, and the one remaining risk (a failure that hits the `COMMIT` itself). New tests cover a transaction that fails with a transient error and is re-run, and a permanent error that is not retried.
- Internal clean-up of the command paths (#31): the checks shared by the sync and async execution of `TursoCommand` live in one helper, and `TursoConnection.GetOpenClient()` returns a non-nullable client (it throws "The connection is not open." as before), which removes the `!` operators in the command, batch and transaction. No behavior change.
- The retrying execution strategy honors the server's throttling signal and no longer depends on a cast (#40): `HranaException.RetryAfter` carries the `Retry-After` header of a failed response (seconds or date), and `TursoRetryingExecutionStrategy` waits at least that long before the next attempt, never more than the configured maximum retry delay. Between attempts it resets the stream through the new `ITursoRelationalConnection.ResetStream()` (resolved from the context's services) instead of `GetDbConnection() as TursoConnection`, which silently did nothing for a wrapped connection. **Breaking only for custom implementations of `ITursoRelationalConnection`**, which must add `ResetStream()`.
- `TursoParameterCollection` validates its input (#39). **Breaking for direct ADO.NET users:**
  - `Add`, `Insert`, `AddRange` and `Remove` reject `null` (`ArgumentNullException`) and a parameter of another provider (`InvalidCastException` with a message that names the expected type); `Contains` and `IndexOf` return `false` / `-1` for a foreign value instead of throwing.
  - Names are compared like the command binds them: after removing one leading `@`, `:` or `$`, so `@id`, `:id` and `id` are the same parameter (they used to be three different ones in lookups). `Contains(string)`, `IndexOf(string)` and the name indexer use this rule.
  - Adding a parameter whose name duplicates one already in the collection throws `ArgumentException`. Unnamed parameters are still accepted here; the command rejects them when it runs (#32).
  - An unknown name in the indexer, `RemoveAt(string)` or an indexer assignment throws `IndexOutOfRangeException` (it was `InvalidOperationException` for a read, a silent no-op for a write and for `RemoveAt`).
  - `AddRange` is atomic: if any item is invalid or duplicated, nothing is added.
  - New typed overloads: `Add(TursoParameter)` and `AddWithValue(string, object?)`.
- `TursoConnection` follows the ADO.NET connection contracts (#35). **Breaking for direct ADO.NET users:**
  - Setting `ConnectionString` while the connection is open throws `InvalidOperationException`.
  - `StateChange` is raised when the connection opens and closes (also from `Dispose`).
  - `ServerVersion` is the server's `sqlite_version()` (asked once per open connection) instead of the constant `libSQL (Hrana)`, and throws `InvalidOperationException` when the connection is closed.
  - `BeginTransaction` rejects `IsolationLevel.Chaos` and undefined values with `ArgumentException`; every other level is accepted and `TursoTransaction.IsolationLevel` reports `Serializable`, the level SQLite really gives.
  - `Open()` is documented not to contact the server: connectivity and credential errors appear at the first command.
- `TursoTransaction` state errors, dispose and savepoints (#36). **Breaking for direct ADO.NET users:**
  - `Commit()` / `Rollback()` (and the async versions) on a transaction that is already committed or rolled back throw `InvalidOperationException` with a clear message instead of sending the statement and returning an opaque server error.
  - `Transaction.Connection` is `null` once the transaction is over, as ADO.NET documents.
  - The rollback issued by `Dispose` / `DisposeAsync` waits at most 5 seconds (it could wait the full 100-second default). It only swallows the failures it can expect (`HranaException`, `HttpRequestException`, `TimeoutException`, `OperationCanceledException`, `InvalidOperationException`), no longer every exception including fatal ones; the reason is kept internally.
  - Savepoints: `SupportsSavepoints` is true and `Save`, `Rollback(name)`, `Release` (and their async versions) run `SAVEPOINT` / `ROLLBACK TO SAVEPOINT` / `RELEASE SAVEPOINT` on the transaction's stream, with the name quoted as an identifier. EF Core now creates savepoints by itself around `SaveChanges` inside a user transaction, so a failed `SaveChanges` no longer leaves the transaction in an unknown state.
- `CommandTimeout` and `Cancel()` now work (#18). The shared HTTP client has no fixed 100-second timeout any more: each request has its own, taken from `TursoCommand.CommandTimeout` (default 100 seconds, so nothing changes unless you set it; `0` means no limit, a negative value throws `ArgumentOutOfRangeException`). A command that runs out of time throws a `TimeoutException` (it used to be a `TaskCanceledException`); the retry strategy still treats it as transient. `DbCommand.Cancel()` cancels the execution in progress from another thread with an `OperationCanceledException`, which is never retried, and does nothing on an idle command. A transaction whose request timed out or was cancelled is handled like any other failed request: the stream is dropped and the next statement is refused until `ROLLBACK`.
- `TursoDataReader` now follows the `DbDataReader` contract (#21). **Breaking for direct ADO.NET users:**
  - `IsClosed` is true after `Close()` / `Dispose()`, no longer after the last row. `Read()` and value access on a closed reader throw `InvalidOperationException`; with `CommandBehavior.CloseConnection` closing the reader closes the connection (the command used to ignore it).
  - Reading a value with no current row (before `Read()`, after it returned false) throws `InvalidOperationException` instead of `ArgumentOutOfRangeException`; a bad column ordinal throws `IndexOutOfRangeException`.
  - `GetEnumerator()` enumerates the rows as `DbDataRecord`, not the values of the current row.
  - `GetString` converts INTEGER and REAL values with the invariant culture instead of throwing `InvalidCastException` (NULL and BLOB still throw it).
  - `GetBytes` and `GetChars` are implemented (they threw `NotSupportedException`); with a null buffer they return the length.
  - `GetDateTime` accepts a Julian day number like the other date methods, through one shared conversion.
  - `GetOrdinal` uses a case-insensitive dictionary built on first use instead of scanning the columns on every call.
  - The public parameterless constructor, which built an unusable empty reader, is removed; readers come from `ExecuteReader`.
  - `SchemaOnly` and `KeyInfo` of `CommandBehavior` are still ignored: the statement runs and returns its rows.
- `TursoCommand` now follows the ADO.NET contracts that EF Core and consumers rely on (#20). **Breaking for direct ADO.NET users:**
  - A command on a connection with a pending transaction must have that transaction assigned (`command.Transaction = transaction`), as with SqlClient and Microsoft.Data.Sqlite; otherwise `InvalidOperationException`. A command whose transaction is completed or belongs to another connection is rejected too. EF Core already assigns it.
  - `BeginTransaction` / `BeginTransactionAsync` while a transaction is pending throw `InvalidOperationException` (SQLite has no nested transactions) instead of failing on the server with an opaque error. The connection forgets its transaction on commit, rollback, dispose and `Close()`.
  - Setting `CommandType` to anything other than `Text` throws `ArgumentException` (it used to be accepted and ignored), and the default is now `Text` instead of the invalid value 0.
  - `ExecuteScalar` / `ExecuteScalarAsync` return `DBNull.Value` for a NULL value and `null` only when there is no row (both used to return `null`).
  - `ExecuteNonQuery` clamps the affected row count to `int.MaxValue` instead of throwing `OverflowException`.
  - `CommandBehavior` is still ignored; the reader contract is tracked in #21.

## [0.0.5-alpha] - 2026-11-20

### Fixed
- Verified on Turso Cloud (#95, #35): a write from a second connection waits for an open write transaction (it completed 427 ms after the commit), so a migration lock heartbeat on a second connection cannot work; the configurable `MigrationsLockTimeout` stays the only protection, now documented. Also found: on Turso Cloud a batch with a statement that does not parse runs the statements before it (a local sqld rejects the whole batch first). The documentation and the test no longer promise the local behavior.
- `MigrationsLockTimeout` and `MigrationsLockWaitTimeout` are now part of the EF service provider cache key. Before, two contexts with the same connection string but different lock timeouts shared one cached service provider, so which timeout applied depended on which context was created first (the wait-limit test waited the default 15 minutes instead of its configured 2 seconds in CI) (#102).
- `==` and `!=` between a decimal arithmetic result and a decimal value (`m.Value % 2 == 1.5m`, `m.Price * m.Quantity == 10m`, `m.A + m.B == m.C`) no longer silently match no rows: the arithmetic is rewritten to `CAST(... AS REAL)`, so it was compared with a TEXT operand, and SQLite never treats REAL and TEXT as equal. The other operand (constant, parameter or column) is now cast to REAL too. The README documents the remaining precision caveat of equality on doubles (#93).
- Waiting for the migration lock no longer loops for ever: after 15 minutes without getting it, `Migrate()` / `MigrateAsync()` throw a `TimeoutException` that explains what holds the lock and how to release it. The limit is `MigrationsLockWaitTimeout` (`Timeout.InfiniteTimeSpan` restores the old behavior). The lock SQL is now constant (the stale age is a parameter, identifiers are delimited with the SQL generation helper) and no longer hard-codes line breaks (#42).
- The migration lock no longer depends on the client clock: its timestamp and the stale cutoff are computed by the server (`strftime('now')`), so clock skew between machines cannot make a live lock look abandoned, and the lock SQL no longer interpolates a client timestamp. A stale lock is now taken over and the `INSERT` retried at once instead of after a one-second sleep (#13).
- Decimal `%` no longer drops the fractional part: SQLite's `%` operator truncates both operands to integers (`5.5 % 2` returned `1`), so `ef_mod` is now translated to the built-in `mod(x, y)` (`5.5 % 2` is `1.5`, with the sign of the dividend like C#). The README documents the 15-digit precision limit of decimal arithmetic in queries (#12).
- **Breaking for existing data:** command parameters are now stored in the same format as `Microsoft.Data.Sqlite`, which the inherited EF Core Sqlite literals and type mappings assume (new internal `TursoValueBinder`): `Guid` is uppercase, `DateOnly` is `yyyy-MM-dd`, `TimeOnly` is `HH:mm:ss.fffffff`, `DateTime` is `yyyy-MM-dd HH:mm:ss.FFFFFFF`, `DateTimeOffset` keeps its offset, `decimal` is TEXT instead of a lossy REAL, `uint`, `ulong`, `ushort`, `sbyte` and enums are INTEGER, and `NaN` / infinities are stored as NULL instead of throwing while serializing. A parameter value of an unsupported type now throws `NotSupportedException` instead of being sent as `ToString()`. Rows written by an earlier version with the old formats (for example a lowercase `Guid` or a `DateOnly` as `MM/dd/yyyy`) are not migrated (#11).
- Decimal aggregates (`Sum`, `Average`, `Min`, `Max`, also over `GroupBy`, nullable and `Distinct` operands) no longer fail on Turso Cloud with `no such function: ef_sum`: the CLR-backed `ef_sum`, `ef_avg`, `ef_min` and `ef_max` functions that the Sqlite provider emits are written as the built-in `SUM`, `AVG`, `MIN` and `MAX` over `CAST(operand AS REAL)`, like the scalar decimal helpers already were. The `Odata_groupby_empty_key` conformance test is no longer skipped (#7).
- A truncated or malformed Hrana response is now always reported as a `HranaException` (with the underlying exception as inner exception, and never with the response body in the message) instead of `FormatException`, `KeyNotFoundException`, `InvalidOperationException` or `JsonException`. A batch whose response does not contain exactly one result per statement is rejected instead of silently shifting the outcomes, and a single statement needs exactly one result. Result entries must now have `"type":"ok"` (or `"error"`), integers and the `affected_row_count` / `last_insert_rowid` fields are validated, and `ExecuteStmtAsync` / `ExecuteBatchAsync` validate their arguments (`ArgumentNullException` / `ArgumentException` for null or blank SQL) (#30).

### Added
- `UseTurso(o => o.MigrationsLockWaitTimeout(...))` sets how long a migrator waits for the migration lock before giving up with a `TimeoutException` (default 15 minutes) (#42).
- `UseTurso(o => o.MigrationsLockTimeout(...))` sets how long the migration lock may go without being renewed before another migrator takes it over (default 5 minutes, unchanged). The lock is not renewed while a migration runs, so set it longer than your slowest migration (#13).
- `HranaException` now derives from `System.Data.Common.DbException`, so `catch (DbException)` in Dapper, EF Core and user code catches Turso errors. It exposes `HranaCode` (the `error.code` of a failed statement, for example `SQLITE_CONSTRAINT`, which was previously discarded) and overrides `IsTransient` (true for the HTTP statuses 408, 425, 429 and 5xx). `TursoTransientExceptionDetector` uses `IsTransient` instead of its own copy of the status list (#17).

### Changed
- The decimal rewriting of the `ef_*` helper functions is now one pass over the whole translated query, run by a query translation postprocessor (`TursoQueryTranslationPostprocessor`, `TursoDecimalFunctionRewriter`), instead of a new rewriter that re-visited the whole subtree at every unary and binary node (quadratic on nested expressions). An `ef_*` function nested in a correlated subquery, a CASE, a join or a projection, which the old rewriter skipped and which failed on the server with `no such function`, is now rewritten too. A test lists the `ef_*` names that `Microsoft.EntityFrameworkCore.Sqlite` contains and fails when a new one appears. `TursoSqlTranslatingExpressionVisitor` and its factory (internal API in a public type) are removed; the standard Sqlite visitor is used (#34).
- New package icon (`assets/icon_final_512.png`, 512x512) for both NuGet packages and the README header; the old `assets/icon.png` is removed. A 128x128 variant (`assets/icon_final.png`) is kept in the repository (#87).
- The Hrana transport types of `EfTurso.Data` are now `internal`, one type per file: `HranaHttpClient`, `HranaExecuteResult`, `NamedArg`, `HranaBatchStatement` and `HranaStatementOutcome`. `TursoConnection.ExecuteBatchAsync` (which exposed them) is internal too; `HranaException` stays public. `HranaStatementOutcome` can no longer be in an illegal state: it is created with `Success(result)` or `Failure(message)` and is either a result or an error. This removes public API, a breaking change for code that used these types directly (#41).
- The two shipped packages now build with analyzers (`AnalysisLevel` latest-recommended), code style enforced in the build, XML documentation generation, package validation and warnings as errors (`src/Directory.Build.props`, new `.editorconfig`). Existing warnings were fixed: nullability of `TursoCommand.CommandText` and `TursoConnection.ConnectionString` now matches the ADO.NET base classes (reads return an empty string instead of `null`), nullable results of the decimal SQL rewriter fail loudly, the design-time services parameter is named like the interface, unused usings and missing braces were removed or added (#25).
- The dependency on the internal types of `Microsoft.EntityFrameworkCore.Sqlite` is contained: the `EF1001` suppression is limited to the four files that use them (instead of every warning showing up, or a project-wide `NoWarn`), and the dependency is now the range `[10.0.10, 10.1.0)` instead of an open-ended minimum. A weekly `EF Core latest patch` workflow builds and tests against the newest 10.0.x patch, and a parity test compares the services registered by `AddEntityFrameworkTurso()` with `AddEntityFrameworkSqlite()` (#22).

## [0.0.4-alpha] - 2026-11-05

### Fixed
- The retrying execution strategy no longer retries a cancellation requested by the caller: only the `HttpClient` timeout (a `TaskCanceledException` wrapping a `TimeoutException`) is transient, and a plain `TaskCanceledException` / `OperationCanceledException` is not. `IOException` is no longer treated as transient (`HttpClient` already wraps network I/O failures in `HttpRequestException`) (#19).
- `TursoConnectionStringBuilder` now derives from `DbConnectionStringBuilder`: quoted values (`Token="a;b"`), the `Data Source` and `AuthToken` synonyms, `ArgumentException` for unknown keys and for segments without `=` (a typo like `Tokem=` no longer connects without authentication), and `ToString()` masks the token (the real value is in `ConnectionString`). `TursoConnection.DataSource` and `Database` return an empty string for a malformed connection string instead of throwing; `Open()` throws (#38).
- `HranaException.Message` for HTTP errors is now a single line of at most 512 characters instead of the whole response body (which could be a large HTML page or contain SQL and data). The complete body is available in the new `HranaException.ResponseBody` property (#28).

### Changed
- `Docs check` workflow: a pull request into `dev` that changes `src/` must update `CHANGELOG.md` and `README.md` (or tick "README not affected").
- README: current alpha version, `--prerelease` install, transport (https / loopback) rules and the lite cloud gate with sequential test projects.

## [0.0.3-alpha] - 2026-10-30

### Fixed
- Flaky test failures (`no such table: ...`) in the `sqld` CI and the Turso Cloud gate: the test projects ran in parallel (`dotnet test EfTurso.slnx`) against the same database while the functional tests dropped all its tables. Workflows now run them one after the other (#55).

## [0.0.2-alpha] - 2026-10-30

### Added
- Pull request and issue templates; contribution guidelines for AI-assisted changes.
- Local `sqld` Docker workflow for tests (`docker-compose.yml`, `test/run-local-tests.ps1`). The test suite now runs against a local `sqld` container by default; Turso Cloud is selected with `TURSO_TEST_TARGET=cloud` (`test/protocol/run-cloud-tests.ps1`).
- Conformance suite: the 76 tests that cannot pass on the Sqlite query pipeline (SQL APPLY and three other Sqlite translation limits) now assert their exact exception instead of failing, so the suite is green by default.
- CI job that runs the full test suite (unit, provider and conformance) against a `sqld` service container on every push and pull request.
- CI skips the test jobs when a change only touches documentation (`ci.yml` `changes` job, `.github/scripts/has-code-changes.sh`); a final `CI OK` job is the status check to require.
- README and CONTRIBUTING document the local `sqld` workflow and the two test tiers (local by default, Turso Cloud as release gate).
- Release gate: the full suite runs against Turso Cloud on pushes to `rc/**` and before every publish (`cloud-tests.yml`, required by `release.yml`).
- The release gate reads its credentials from the `TURSO` GitHub environment.

### Changed
- The Turso Cloud release gate runs a lite suite (unit and provider tests plus the `CloudSmoke` functional classes) instead of all 2231 tests; the full cloud suite is a manual `suite: full` dispatch of `cloud-tests.yml` (#67).

### Fixed
- `HranaHttpClient` no longer reuses a stale stream baton: a failed request outside a transaction resets it, and a response without `baton` clears it. A failure inside a transaction marks the client as broken, so later statements throw `InvalidOperationException` until `ROLLBACK` instead of silently running outside the transaction (#29).
- `TursoParameter.Direction` defaults to `ParameterDirection.Input`; `ParameterName` and `SourceColumn` are non-null (empty by default) like the base class. Commands throw `NotSupportedException` for `Output`, `InputOutput` and `ReturnValue` parameters instead of ignoring them (#26).
- `HranaHttpClient` rejects URLs that could send the bearer token in clear text: only `https` (and `libsql://`) is accepted, `http` only for loopback hosts such as a local `sqld`; malformed URLs and URLs with user info throw `ArgumentException` (#10).
- `TursoConnection.DataSource` no longer returns the whole connection string (auth token included); it returns the server host only. `Database` now returns the `Database` value from the connection string (empty when unset) instead of the constant `"turso"`.

## [0.0.1-alpha]

First public alpha.

### Added
- `EfTurso.Data`: ADO.NET provider (`TursoConnection`, `TursoCommand`, `TursoDataReader`,
  `TursoTransaction`) over the Hrana `/v2/pipeline` HTTP protocol, with batch execution.
- `EfTurso`: EF Core 10 provider, enabled with `UseTurso(...)`. LINQ translation,
  type mapping, SQL generation and migrations are inherited from the Sqlite provider.
- Design-time services for `dotnet ef` and a migrations history repository with lock handling.
- Retry execution strategy for transient network errors.
- Unit tests and a cloud-gated functional/conformance suite.

### Known limitations
- Turso Cloud only; no local `sqld` workflow yet (#2).
- Some aggregates over `GroupBy` fail with `no such function: ef_sum` (#7).
- Depends on EF Core internals; only EF Core 10.x is supported.

[Unreleased]: https://github.com/GCaringi/EfTurso/compare/v11.0.1-beta...HEAD
[11.0.1-beta]: https://github.com/GCaringi/EfTurso/compare/v11.0.1-alpha...v11.0.1-beta
[10.0.1-beta]: https://github.com/GCaringi/EfTurso/compare/v10.0.1-alpha...v10.0.1-beta
[11.0.1-alpha]: https://github.com/GCaringi/EfTurso/compare/v11.0.0-alpha.1...v11.0.1-alpha
[11.0.0-alpha.1]: https://github.com/GCaringi/EfTurso/compare/v10.0.0-alpha.1...v11.0.0-alpha.1
[10.0.1-alpha]: https://github.com/GCaringi/EfTurso/compare/v10.0.0-alpha.1...v10.0.1-alpha
[10.0.0-alpha.1]: https://github.com/GCaringi/EfTurso/compare/v0.0.7-alpha...v10.0.0-alpha.1
[0.0.7-alpha]: https://github.com/GCaringi/EfTurso/compare/v0.0.6-alpha...v0.0.7-alpha
[0.0.6-alpha]: https://github.com/GCaringi/EfTurso/compare/v0.0.5-alpha...v0.0.6-alpha
[0.0.5-alpha]: https://github.com/GCaringi/EfTurso/compare/v0.0.4-alpha...v0.0.5-alpha
[0.0.4-alpha]: https://github.com/GCaringi/EfTurso/compare/v0.0.3-alpha...v0.0.4-alpha
[0.0.3-alpha]: https://github.com/GCaringi/EfTurso/compare/v0.0.2-alpha...v0.0.3-alpha
[0.0.2-alpha]: https://github.com/GCaringi/EfTurso/compare/v0.0.1-alpha...v0.0.2-alpha
[0.0.1-alpha]: https://github.com/GCaringi/EfTurso/releases/tag/v0.0.1-alpha
