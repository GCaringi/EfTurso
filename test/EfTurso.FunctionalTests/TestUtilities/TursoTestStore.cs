using System.Data;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.FunctionalTests.TestUtilities;

/// <summary>
/// Test store backed by a single shared Turso database: the local <c>sqld</c> container by default,
/// or Turso Cloud (TURSO_URL/TURSO_TOKEN) with <c>TURSO_TEST_TARGET=cloud</c> — see <see cref="TursoTestTarget"/>.
///
/// Unlike Sqlite (one file per store), a Turso Cloud database is created out-of-band via the
/// dashboard/CLI and always exists, so the store never creates/deletes databases. Instead every
/// initialization drops all non-sqlite_* tables and recreates the model schema via
/// <c>EnsureCreated</c> — see <see cref="RecreateStore"/> on the fixtures, which makes each test
/// class start from a pristine schema regardless of what other (serialized) cloud tests did.
///
/// When the selected target is not available, tests are skipped via the class-level
/// <see cref="TursoCloudConditionAttribute"/> (see <c>ConditionalFactTestCase</c>); this guard is a
/// safety net for any test method that reaches <see cref="AddProviderOptions"/> anyway.
/// </summary>
public class TursoTestStore : RelationalTestStore
{
    public const int CommandTimeout = 30;

    public static TursoTestStore GetOrCreate(string name, bool shared = true)
        => new(name, shared);

    public static TursoTestStore Create(string name)
        => new(name, shared: false);

    private TursoTestStore(string name, bool shared)
        : base(name, shared, CreateConnection())
    {
    }

    private static bool _envLoaded;
    private static readonly object _envLock = new();

    public static void EnsureEnvLoaded()
    {
        if (_envLoaded)
        {
            return;
        }

        lock (_envLock)
        {
            if (_envLoaded)
            {
                return;
            }

            _envLoaded = true;

            // The .env file only holds Turso Cloud credentials; the local sqld needs none.
            if (!TursoTestTarget.IsCloud
                || (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_URL"))
                    && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_TOKEN"))))
            {
                return;
            }

            var currentDir = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (currentDir != null)
            {
                var candidates = new[]
                {
                    Path.Combine(currentDir.FullName, ".env"),
                    Path.Combine(currentDir.FullName, "test", "protocol", ".env")
                };
                foreach (var path in candidates)
                {
                    if (File.Exists(path))
                    {
                        foreach (var line in File.ReadAllLines(path))
                        {
                            var trimmed = line.Trim();
                            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#") || !trimmed.Contains('='))
                            {
                                continue;
                            }

                            var parts = trimmed.Split('=', 2);
                            var key = parts[0].Trim();
                            var val = parts[1].Trim().Trim('"', '\'');
                            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                            {
                                Environment.SetEnvironmentVariable(key, val);
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_URL"))
                            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_TOKEN")))
                        {
                            return;
                        }
                    }
                }
                currentDir = currentDir.Parent;
            }
        }
    }

    /// <summary>True when the selected target (local sqld or Turso Cloud) can be used.</summary>
    public static bool TargetAvailable
    {
        get
        {
            EnsureEnvLoaded();
            return TursoTestTarget.IsAvailable;
        }
    }

    public static string TargetConnectionString
    {
        get
        {
            EnsureEnvLoaded();
            return TursoTestTarget.ConnectionString;
        }
    }

    private static TursoConnection CreateConnection()
        => new(TargetAvailable ? TargetConnectionString : "Server=;Token=");

    public override DbContextOptionsBuilder AddProviderOptions(DbContextOptionsBuilder builder)
    {
        if (!TargetAvailable)
        {
            // Normally unreachable: the class-level TursoCloudConditionAttribute skips all
            // [Theory]/[Fact] tests when the target is not available.
            throw new InvalidOperationException(TursoTestTarget.SkipReason);
        }

        // Pass the store's TursoConnection *instance*, not the connection string (mirroring
        // SqliteTestStore.AddProviderOptions): the spec-suite transaction helpers
        // (ExecuteWithStrategyInTransactionAsync -> fixture.UseTransaction) hand the store's
        // connection's DbTransaction to the test context, and RelationalTransaction requires
        // reference equality between the transaction's connection and the context's connection.
        // With a connection string each context would create its own TursoConnection and every
        // transaction-wrapped test would fail with "transaction is not associated with the
        // current connection".
        return builder.UseTurso(
            Connection,
            b =>
            {
                b.CommandTimeout(CommandTimeout);
                b.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);
            });
    }

    public override Task<TestStore> InitializeAsync(
        IServiceProvider? serviceProvider,
        Func<DbContext>? createContext,
        Func<DbContext, Task>? seed = null,
        Func<DbContext, Task>? clean = null)
        => TargetAvailable
            ? base.InitializeAsync(serviceProvider, createContext, seed, clean)
            : Task.FromResult<TestStore>(this);

    /// <summary>
    /// Drops every user table and, unless told otherwise, creates the ones of the model again, empty.
    /// </summary>
    public override async Task CleanAsync(DbContext context, bool createTables = true)
    {
        await DropAllTablesAsync();

        if (createTables && TargetAvailable)
        {
            await context.Database.EnsureCreatedResilientlyAsync();
        }
    }

    /// <summary>
    /// Initializes the shared cloud database for a fixture: drop all user tables, recreate the
    /// model schema via <c>EnsureCreated</c>, then seed. Mirrors <c>SqlServerTestStore</c>, which
    /// performs schema creation in this slot (the base <see cref="TestStore"/> implementation only
    /// cleans and seeds, assuming the schema already exists — true for Sqlite's prebuilt
    /// <c>northwind.db</c>, not for an empty Turso Cloud database).
    ///
    /// The explicit <see cref="DropAllTablesAsync"/> is required because the fixture's own
    /// <c>CleanAsync</c> is the base no-op; without it a second run seeds into the tables left
    /// behind by the previous run and fails with UNIQUE constraint violations.
    /// </summary>
    protected override async Task InitializeAsync(
        Func<DbContext> createContext,
        Func<DbContext, Task>? seed,
        Func<DbContext, Task>? clean)
    {
        await using var context = createContext();

        if (clean != null)
        {
            await clean(context);
        }

        await DropAllTablesAsync();
        await context.Database.EnsureCreatedResilientlyAsync();

        if (seed != null)
        {
            await seed(context);
        }
    }

    /// <summary>
    /// Instance wrapper over <see cref="DropAllTablesAsync(string)"/> that no-ops when cloud
    /// credentials are not configured (the conformance suite is skip-gated via
    /// <see cref="TursoCloudConditionAttribute"/>; the Fase 3 smoke tests use their own
    /// <c>[TursoFact]</c> gate).
    /// </summary>
    private Task DropAllTablesAsync()
        => TargetAvailable ? DropAllTablesAsync(ConnectionString) : Task.CompletedTask;

    /// <summary>
    /// Drops every user table/view in the given Turso Cloud database so the next
    /// <c>EnsureCreated</c> starts from an empty schema.
    ///
    /// This must issue <c>PRAGMA foreign_keys = OFF</c> and every <c>DROP</c> as <b>one</b>
    /// <see cref="TursoConnection.ExecuteBatchAsync"/> call (one Hrana pipeline / one libSQL
    /// session), not as separate <see cref="System.Data.Common.DbCommand"/> executions. Verified
    /// against Turso Cloud: the pragma does not reliably survive a round trip
    /// back to the client and out again on a new request — even when the connection/baton is reused
    /// — so a `PRAGMA OFF` followed later by a separate `DROP TABLE` call can silently run with FK
    /// enforcement back ON. That is what produced the "no such table: main.&lt;parent&gt;" error
    /// while dropping a child whose parent a previous (partial) run had already removed, which then
    /// left the store half-dropped and self-poisoned every subsequent run. Batching the whole
    /// sequence into a single call keeps it on one session, so FK enforcement is genuinely off for
    /// every drop — no dependency ordering or stub-table workarounds are needed as a result.
    ///
    /// A batch failure is surfaced immediately instead of being swallowed: continuing past a real
    /// drop failure is exactly what let the store limp on into cascading UNIQUE-constraint failures
    /// during seeding in the old implementation.
    /// </summary>
    public static async Task DropAllTablesAsync(string connectionString)
    {
        await using var connection = new TursoConnection(connectionString, ProviderEngine.Instance);
        await connection.OpenAsync();

        var schema = await connection.ExecuteBatchAsync(new List<HranaBatchStatement>
        {
            new("SELECT name, type FROM sqlite_master WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite_%' AND substr(name, 1, 8) <> '__turso_'", WantRows: true)
        });

        if (schema[0].IsError)
        {
            throw new InvalidOperationException($"DropAllTablesAsync: failed to read sqlite_master: {schema[0].ErrorMessage}");
        }

        var tables = new List<string>();
        var views = new List<string>();
        foreach (var row in schema[0].Result!.Rows)
        {
            var name = (string)row[0]!;
            var type = (string)row[1]!;
            (string.Equals(type, "view", StringComparison.OrdinalIgnoreCase) ? views : tables).Add(name);
        }

        if (tables.Count == 0 && views.Count == 0)
        {
            return;
        }

        var statements = new List<HranaBatchStatement> { new("PRAGMA foreign_keys = OFF") };
        statements.AddRange(views.Select(v => new HranaBatchStatement($"DROP VIEW IF EXISTS \"{v}\"")));
        statements.AddRange(tables.Select(t => new HranaBatchStatement($"DROP TABLE IF EXISTS \"{t}\"")));
        statements.Add(new HranaBatchStatement("PRAGMA foreign_keys = ON"));

        var outcomes = await connection.ExecuteBatchAsync(statements);

        var errors = outcomes
            .Zip(statements, (outcome, stmt) => (outcome, stmt))
            .Where(x => x.outcome.IsError)
            .Select(x => $"  {x.stmt.Sql} -> {x.outcome.ErrorMessage}")
            .ToList();

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "DropAllTablesAsync failed to reset the shared Turso Cloud database; leaving it as-is "
                + "rather than proceeding into EnsureCreated/seed against a half-dropped schema:\n"
                + string.Join('\n', errors));
        }
    }
}

/// <summary>
/// Factory producing <see cref="TursoTestStore"/> instances. Mirrors
/// <c>SqliteTestStoreFactory</c>: registers the Turso provider services and provides a
/// <see cref="TestSqlLoggerFactory"/> for SQL-baseline assertions.
/// </summary>
public class TursoTestStoreFactory : RelationalTestStoreFactory
{
    public static TursoTestStoreFactory Instance { get; } = new();

    protected TursoTestStoreFactory()
    {
    }

    public override TestStore Create(string storeName)
        => TursoTestStore.Create(storeName);

    public override TestStore GetOrCreate(string storeName)
        => TursoTestStore.GetOrCreate(storeName);

    public override IServiceCollection AddProviderServices(IServiceCollection serviceCollection)
        => serviceCollection.AddEntityFrameworkTurso();
}

/// <summary>
/// Northwind store factory for the conformance suite, mirroring
/// <c>SqliteNorthwindTestStoreFactory</c>. The shared store name keeps every Northwind fixture
/// family (query, updates, bulk updates, ...) on the same logical store; each test class still
/// re-initializes the schema because the fixtures set <see cref="SharedStoreFixtureBase{TContext}.RecreateStore"/>.
/// </summary>
public class TursoNorthwindTestStoreFactory : TursoTestStoreFactory
{
    public static new TursoNorthwindTestStoreFactory Instance { get; } = new();

    protected TursoNorthwindTestStoreFactory()
    {
    }

    public override TestStore GetOrCreate(string storeName)
        => TursoTestStore.GetOrCreate("northwind");
}
