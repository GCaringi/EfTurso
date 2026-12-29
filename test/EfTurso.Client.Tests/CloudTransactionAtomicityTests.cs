using System.Diagnostics;
using System.Globalization;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>Runs alone: another writer waiting for the lock could make the server end a long transaction.</summary>
[CollectionDefinition("TransactionAtomicity", DisableParallelization = true)]
public sealed class TransactionAtomicityCollection
{
}

/// <summary>
/// A transaction spans several HTTP requests tied together by the baton (#148). These tests prove that a statement
/// which returns rows does not make a later request run outside the transaction: nothing may be visible to another
/// connection while it is open, and nothing may persist after the rollback. Tagged CloudSmoke because the doubt is
/// about Turso Cloud.
/// </summary>
[Collection("TransactionAtomicity")]
[Trait("Category", "CloudSmoke")]
public class CloudTransactionAtomicityTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string Seed = "1:seed";

    private static string UniqueTableName => "cloud_atomicity_" + Guid.NewGuid().ToString("N")[..8];

    private static async Task<object?> ScalarAsync(TursoConnection connection, string sql, System.Data.Common.DbTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    // Every row of the table as "id:value", so one comparison shows inserts and updates that leaked.
    private static async Task<string> SnapshotAsync(TursoConnection connection, string table, System.Data.Common.DbTransaction? transaction = null)
        => Convert.ToString(
            await ScalarAsync(connection, $"SELECT group_concat(id || ':' || v, ',') FROM (SELECT id, v FROM {table} ORDER BY id)", transaction),
            CultureInfo.InvariantCulture)!;

    /// <summary>Records the address of each request and the base_url of its answer.</summary>
    private sealed class BaseUrlRecorder() : DelegatingHandler(new SocketsHttpHandler())
    {
        public List<(Uri Address, string? Baton, string? BaseUrl)> Exchanges { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            var answer = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!;
            Exchanges.Add((request.RequestUri!, answer["baton"]?.GetValue<string>(), answer["base_url"]?.GetValue<string>()));
            return response;
        }
    }

    private static async Task RunAsync(Func<TursoConnection, TursoConnection, string, Task> test)
    {
        var table = UniqueTableName;
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await using var observer = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        await observer.OpenAsync();
        try
        {
            await ScalarAsync(connection, $"CREATE TABLE {table} (id INTEGER PRIMARY KEY, v TEXT NOT NULL)");
            await ScalarAsync(connection, $"INSERT INTO {table} (id, v) VALUES (1, 'seed')");
            await test(connection, observer, table);
        }
        finally
        {
            await ScalarAsync(observer, $"DROP TABLE IF EXISTS {table}");
        }
    }

    [TursoFact]
    public Task Writes_after_row_returning_statements_stay_in_the_transaction()
        => RunAsync(async (connection, observer, table) =>
        {
            await using (var transaction = await connection.BeginTransactionAsync())
            {
                // The first request carries the deferred BEGIN and returns rows.
                Assert.Equal(Seed, await SnapshotAsync(connection, table, transaction));
                await ScalarAsync(connection, $"INSERT INTO {table} (id, v) VALUES (2, 'insert')", transaction);
                Assert.Equal(3L, await ScalarAsync(connection, $"INSERT INTO {table} (v) VALUES ('returning') RETURNING id", transaction));
                await ScalarAsync(connection, $"UPDATE {table} SET v = 'updated' WHERE id = 1", transaction);

                Assert.Equal("1:updated,2:insert,3:returning", await SnapshotAsync(connection, table, transaction));
                Assert.Equal(Seed, await SnapshotAsync(observer, table));

                await transaction.RollbackAsync();
            }

            Assert.Equal(Seed, await SnapshotAsync(observer, table));
        });

    [TursoFact]
    public Task A_statement_that_rolls_the_transaction_back_stops_it()
        => RunAsync(async (connection, observer, table) =>
        {
            await using (var transaction = await connection.BeginTransactionAsync())
            {
                await ScalarAsync(connection, $"INSERT INTO {table} (id, v) VALUES (2, 'undone')", transaction);

                // The conflict makes SQLite roll the whole transaction back, but the stream stays open: without the
                // get_autocommit check (#149) the next statement would be saved outside the transaction.
                await Assert.ThrowsAsync<HranaException>(
                    () => ScalarAsync(connection, $"INSERT OR ROLLBACK INTO {table} (id, v) VALUES (1, 'conflict')", transaction));
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => ScalarAsync(connection, $"INSERT INTO {table} (id, v) VALUES (3, 'outside')", transaction));

                await transaction.RollbackAsync();
            }

            Assert.Equal(Seed, await SnapshotAsync(observer, table));
            Assert.Equal(Seed, await SnapshotAsync(connection, table)); // the connection works again
        });

    [TursoFact]
    public async Task The_requests_of_a_transaction_go_where_the_server_asks()
    {
        using var recorder = new BaseUrlRecorder();
        using var http = new HttpClient(recorder);
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString, http);
        await connection.OpenAsync();
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(1L, await ScalarAsync(connection, "SELECT 1", transaction));
            }

            await transaction.RollbackAsync();
        }

        // Whether the server uses base_url depends on how it is deployed (#144). The host is not printed.
        var moved = recorder.Exchanges.Where(e => e.BaseUrl is not null).ToList();
        output.WriteLine($"#144: {moved.Count} of {recorder.Exchanges.Count} answers had a base_url, "
            + $"{moved.Count(e => new Uri(e.BaseUrl!).Host != recorder.Exchanges[0].Address.Host)} of them on another host.");

        Assert.Equal(4, recorder.Exchanges.Count);
        var expected = recorder.Exchanges[0].Address;
        foreach (var exchange in recorder.Exchanges)
        {
            Assert.Equal(expected, exchange.Address);
            expected = exchange.BaseUrl is null ? expected : new Uri(exchange.BaseUrl.TrimEnd('/') + "/v3/pipeline");
        }
    }

    [TursoFact]
    public Task A_transaction_of_many_requests_stays_one_transaction()
        => RunAsync(async (connection, observer, table) =>
        {
            const int Rounds = 20;
            var elapsed = Stopwatch.StartNew();
            await using (var transaction = await connection.BeginTransactionAsync())
            {
                for (var round = 0; round < Rounds; round++)
                {
                    await ScalarAsync(connection, $"INSERT INTO {table} (v) VALUES ('plain')", transaction);
                    await ScalarAsync(connection, $"INSERT INTO {table} (v) VALUES ('returning') RETURNING id", transaction);
                    Assert.Equal(1L + (2 * (round + 1)), await ScalarAsync(connection, $"SELECT COUNT(*) FROM {table}", transaction));
                }

                output.WriteLine($"#148: {Rounds * 3} requests in one transaction, {elapsed.ElapsedMilliseconds} ms.");
                Assert.Equal(Seed, await SnapshotAsync(observer, table));

                await transaction.RollbackAsync();
            }

            Assert.Equal(Seed, await SnapshotAsync(observer, table));
        });
}
