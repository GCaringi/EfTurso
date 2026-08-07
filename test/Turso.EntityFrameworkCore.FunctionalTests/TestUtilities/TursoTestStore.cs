using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Turso.Data;
using Xunit;

namespace Turso.EntityFrameworkCore.FunctionalTests.TestUtilities;

/// <summary>
/// Test store backed by a single shared Turso Cloud database (TURSO_URL/TURSO_TOKEN).
///
/// Unlike Sqlite (one file per store), a Turso Cloud database is created out-of-band via the
/// dashboard/CLI and always exists, so the store never creates/deletes databases. Instead every
/// initialization drops all non-sqlite_* tables and recreates the model schema via
/// <c>EnsureCreated</c> — see <see cref="RecreateStore"/> on the fixtures, which makes each test
/// class start from a pristine schema regardless of what other (serialized) cloud tests did.
///
/// When TURSO_URL/TURSO_TOKEN are not set, tests are skipped via the class-level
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

    /// <summary>True when Turso Cloud credentials are available in the environment.</summary>
    public static bool CredentialsConfigured
        => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_URL"))
            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_TOKEN"));

    public static string CloudConnectionString
        => $"Server={Environment.GetEnvironmentVariable("TURSO_URL")};Token={Environment.GetEnvironmentVariable("TURSO_TOKEN")}";

    private static TursoConnection CreateConnection()
        => new(CredentialsConfigured ? CloudConnectionString : "Server=;Token=");

    public override DbContextOptionsBuilder AddProviderOptions(DbContextOptionsBuilder builder)
    {
        if (!CredentialsConfigured)
        {
            // Normally unreachable: the class-level TursoCloudConditionAttribute skips all
            // [ConditionalTheory]/[ConditionalFact] tests when credentials are absent.
            throw new InvalidOperationException(
                "TURSO_URL and TURSO_TOKEN are not set; the Turso conformance suite requires cloud credentials.");
        }

        return builder.UseTurso(
            ConnectionString,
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
        => CredentialsConfigured
            ? base.InitializeAsync(serviceProvider, createContext, seed, clean)
            : Task.FromResult<TestStore>(this);

    /// <summary>
    /// Drops every user table so the next <c>EnsureCreated</c> starts from an empty schema.
    /// Mirrors the cleanup used by the hand-written cloud tests.
    /// </summary>
    public override Task CleanAsync(DbContext context)
        => DropAllTablesAsync();

    private async Task DropAllTablesAsync()
    {
        if (!CredentialsConfigured)
        {
            return;
        }

        await using (var connection = new TursoConnection(ConnectionString))
        {
            await connection.OpenAsync();

            var tables = new List<string>();
            await using (var select = connection.CreateCommand())
            {
                select.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
                await using var reader = await select.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    tables.Add(reader.GetString(0));
                }
            }

            foreach (var table in tables)
            {
                await using var drop = connection.CreateCommand();
                drop.CommandText = $"DROP TABLE IF EXISTS \"{table}\"";
                await drop.ExecuteNonQueryAsync();
            }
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
