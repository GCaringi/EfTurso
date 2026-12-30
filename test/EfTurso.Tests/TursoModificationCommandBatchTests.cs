using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace EfTurso.Tests;

/// <summary>
/// What <c>SaveChanges</c> sends when it changes several rows (#143, #275), against a fake server: the requests, the limits
/// of a batch and the entity reported for a failure. The results on a real server are checked by the functional tests.
/// </summary>
public class TursoModificationCommandBatchTests
{
    private sealed class Item
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public byte[]? Data { get; set; }
    }

    private sealed class TestContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Item>().Property(i => i.Name).IsConcurrencyToken();
    }

    /// <summary>Answers each statement: a new id for an insert, one affected row for an update or a delete.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        private long _lastId;
        private bool _changedNothing;

        // One entry per request, with the SQL of its statements. "batch:" marks the statements of a Hrana batch.
        public List<List<string>> Requests { get; } = [];

        public List<int> ParametersPerStatement { get; } = [];

        // The statement that has this text as a parameter fails.
        public string? FailsOn { get; init; }

        // The update or delete that has this text as a parameter matches no row.
        public string? MatchesNothing { get; set; }

        // Called after each request, to change the data between one and the next.
        public Action<FakeServer>? AfterRequest { get; init; }

        // The COMMIT inside a batch fails with this code.
        public string? CommitFails { get; init; }

        // The COMMIT inside a batch has neither a result nor an error.
        public bool CommitIsNotAnswered { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var requests = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["requests"]!.AsArray();
            var sent = new List<string>();
            Requests.Add(sent);

            var results = new List<string>();
            foreach (var entry in requests)
            {
                results.Add(entry!["type"]!.GetValue<string>() switch
                {
                    "execute" => Execute(entry["stmt"]!, sent),
                    "batch" => Batch(entry["batch"]!["steps"]!.AsArray(), sent),
                    "get_autocommit" => "{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":false}}",
                    _ => "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}",
                });
            }

            AfterRequest?.Invoke(this);
            var ends = sent[^1] is "COMMIT" or "ROLLBACK" || requests[^1]!["type"]!.GetValue<string>() == "close";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"{{\"baton\":{(ends ? "null" : "\"b\"")},\"results\":[{string.Join(",", results)}]}}", Encoding.UTF8, "application/json"),
            };
        }

        private string Execute(JsonNode statement, List<string> sent)
        {
            sent.Add(Sql(statement));
            return Run(statement) is { } result
                ? $"{{\"type\":\"ok\",\"response\":{{\"type\":\"execute\",\"result\":{result}}}}}"
                : "{\"type\":\"error\",\"error\":{\"message\":\"it failed\",\"code\":\"SQLITE_CONSTRAINT\"}}";
        }

        private string Batch(JsonArray steps, List<string> sent)
        {
            var results = new List<string>();
            var errors = new List<string>();
            var failed = false;
            foreach (var step in steps)
            {
                // Every step depends on the one before it, except the ROLLBACK, which runs when the COMMIT did not work.
                var sql = Sql(step!["stmt"]!);
                var condition = step["condition"]?["type"]?.GetValue<string>();
                Assert.Equal(sql == "ROLLBACK" ? "and" : results.Count == 0 ? null : "ok", condition);
                if (sql == "ROLLBACK" ? !failed : failed)
                {
                    results.Add("null");
                    errors.Add("null");
                    continue;
                }

                var isCheck = sql.Contains("changes()", StringComparison.Ordinal);
                sent.Add(isCheck ? "batch: check" : "batch: " + sql);
                var code = isCheck ? (_changedNothing ? "SQLITE_ERROR" : null) : sql == "COMMIT" ? CommitFails : null;
                var result = code is null ? Run(step["stmt"]!) : null;
                if (result is null)
                {
                    failed = true;
                    errors.Add($"{{\"message\":\"it failed\",\"code\":\"{code ?? "SQLITE_CONSTRAINT"}\"}}");
                }
                else
                {
                    errors.Add("null");
                }

                results.Add(result is null || (sql == "COMMIT" && CommitIsNotAnswered) ? "null" : result);
            }

            return $"{{\"type\":\"ok\",\"response\":{{\"type\":\"batch\",\"result\":{{\"step_results\":[{string.Join(",", results)}],\"step_errors\":[{string.Join(",", errors)}]}}}}}}";
        }

        private static string Sql(JsonNode statement) => statement["sql"]!.GetValue<string>();

        // The result of one statement, or null when it fails.
        private string? Run(JsonNode statement)
        {
            var arguments = statement["named_args"]!.AsArray();
            ParametersPerStatement.Add(arguments.Count);
            bool Has(string? text) => text is not null && arguments.Any(a => a!["value"]!["value"]?.ToString() == text);

            if (Has(FailsOn))
            {
                return null;
            }

            _changedNothing = Has(MatchesNothing);
            var sql = Sql(statement);
            var value = sql.Contains("RETURNING \"Id\"", StringComparison.Ordinal) ? ++_lastId
                : sql.Contains("RETURNING 1", StringComparison.Ordinal) ? 1
                : (long?)null;
            var rows = value is null || Has(MatchesNothing) ? "" : $"[{{\"type\":\"integer\",\"value\":\"{value}\"}}]";
            var columns = value is null ? "" : "{\"name\":\"c\",\"decltype\":null}";
            return $"{{\"cols\":[{columns}],\"rows\":[{rows}],\"affected_row_count\":1,\"last_insert_rowid\":null}}";
        }
    }

    private static TestContext CreateContext(
        FakeServer server, int? maxBatchSize = null, AutoTransactionBehavior transactions = AutoTransactionBehavior.WhenNeeded, IInterceptor? interceptor = null,
        Action<TursoDbContextOptionsBuilder>? configure = null)
    {
        var options = new DbContextOptionsBuilder()
            .UseTurso("Server=https://db.example", o =>
            {
                o.UseHttpClient(new HttpClient(new NewStreamHandler(server)));
                if (maxBatchSize is { } size)
                {
                    o.MaxBatchSize(size);
                }

                configure?.Invoke(o);
            });
        if (interceptor is not null)
        {
            options.AddInterceptors(interceptor);
        }

        var context = new TestContext(options.Options);
        context.Database.AutoTransactionBehavior = transactions;
        return context;
    }

    private static Item[] Add(TestContext context, int count)
    {
        var items = Enumerable.Range(1, count).Select(i => new Item { Name = "item " + i }).ToArray();
        context.AddRange(items.AsEnumerable());
        return items;
    }

    private static async Task<int> SaveAsync(TestContext context, bool async)
        => async ? await context.SaveChangesAsync() : context.SaveChanges();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Several_rows_travel_in_one_request_and_get_their_own_keys(bool async)
    {
        var server = new FakeServer();
        await using var context = CreateContext(server);
        var items = Add(context, 20);

        Assert.Equal(20, await SaveAsync(context, async));

        // BEGIN, each row with its check, COMMIT.
        var sent = Assert.Single(server.Requests);
        Assert.Equal(42, sent.Count);
        Assert.Equal("batch: BEGIN", sent[0]);
        Assert.Equal("batch: COMMIT", sent[^1]);
        Assert.All(sent[1..^1].Chunk(2), pair =>
        {
            Assert.StartsWith("batch: INSERT", pair[0], StringComparison.Ordinal);
            Assert.Equal("batch: check", pair[1]);
        });
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (long)i), items.Select(i => i.Id));

        // Every statement carries its own two parameters only.
        Assert.Equal(20, server.ParametersPerStatement.Count(count => count == 2));
        Assert.All(server.ParametersPerStatement, count => Assert.True(count is 0 or 2));
    }

    [Fact]
    public async Task One_row_is_still_one_plain_request_without_a_transaction()
    {
        var server = new FakeServer();
        await using var context = CreateContext(server);
        Add(context, 1);

        await context.SaveChangesAsync();

        var sql = Assert.Single(Assert.Single(server.Requests));
        Assert.StartsWith("INSERT", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, new[] { 2, 1, 1, 1, 1, 1 })] // one row per request, as before
    [InlineData(2, new[] { 3, 2, 1, 1 })]
    [InlineData(null, new[] { 12 })] // BEGIN, 5 rows with their checks, COMMIT
    public async Task MaxBatchSize_limits_the_rows_of_a_request(int? maxBatchSize, int[] expected)
    {
        var server = new FakeServer();
        await using var context = CreateContext(server, maxBatchSize);
        Add(context, 5);

        await context.SaveChangesAsync();

        Assert.Equal(expected, server.Requests.Select(r => r.Count));
    }

    [Fact]
    public async Task The_default_is_500_rows()
    {
        var server = new FakeServer();
        await using var context = CreateContext(server);
        Add(context, 501);

        await context.SaveChangesAsync();

        Assert.Equal([501, 1, 1], server.Requests.Select(r => r.Count));
    }

    [Fact]
    public async Task Contexts_with_a_different_MaxBatchSize_do_not_share_it()
    {
        foreach (var (size, requests) in new[] { (1, 5), (4, 1), (1, 5) })
        {
            var server = new FakeServer();
            await using var context = CreateContext(server, size);
            Add(context, 4);
            await context.SaveChangesAsync();
            Assert.Equal(requests, server.Requests.Count);
        }
    }

    [Fact]
    public async Task Large_values_close_a_batch_early_and_a_single_large_row_is_still_sent()
    {
        var server = new FakeServer();
        await using var context = CreateContext(server);
        foreach (var mebibytes in new[] { 1, 1, 1, 5, 1 })
        {
            context.Add(new Item { Data = new byte[mebibytes << 20] });
        }

        Assert.Equal(5, await context.SaveChangesAsync());

        // 1 MiB is 1.4 MB in base64, so two fit into the 4 MiB of a request.
        Assert.Equal([3, 1, 1, 1, 1], server.Requests.Select(r => r.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Several_rows_take_one_request_with_the_end_of_the_context_included(bool async)
    {
        var server = new FakeServer();
        await using (var context = CreateContext(server))
        {
            Add(context, 2);
            await SaveAsync(context, async);
        }

        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failed_statement_reports_only_its_own_entity(bool async)
    {
        var server = new FakeServer { FailsOn = "item 3" };
        await using var context = CreateContext(server);
        var items = Add(context, 5);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(context, async));

        Assert.Same(items[2], Assert.Single(ex.Entries).Entity);
        Assert.Equal("SQLITE_CONSTRAINT", Assert.IsType<HranaException>(ex.InnerException).HranaCode);
        Assert.Equal("batch: ROLLBACK", Assert.Single(server.Requests)[^1]);
    }

    [Theory]
    [InlineData("SQLITE_CONSTRAINT", false)]
    [InlineData("SQLITE_BUSY", true)] // nothing was saved, so it is safe to try again
    public async Task A_COMMIT_that_fails_is_a_DbUpdateException(string code, bool transient)
    {
        var server = new FakeServer { CommitFails = code };
        await using var context = CreateContext(server);
        Add(context, 2);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        var inner = Assert.IsType<HranaException>(ex.InnerException);
        Assert.Equal((code, transient), (inner.HranaCode, inner.IsTransient));
        Assert.Equal("batch: ROLLBACK", Assert.Single(server.Requests)[^1]);
    }

    [Fact]
    public async Task A_COMMIT_without_an_answer_does_not_pass_for_a_save()
    {
        var server = new FakeServer { CommitIsNotAnswered = true };
        await using var context = CreateContext(server);
        Add(context, 2);

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        Assert.All(context.ChangeTracker.Entries(), entry => Assert.Equal(EntityState.Added, entry.State));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_row_that_is_gone_is_a_concurrency_conflict_of_its_entity(bool async)
    {
        var server = new FakeServer { MatchesNothing = "item 2" };
        await using var context = CreateContext(server);
        var items = Enumerable.Range(1, 4).Select(i => new Item { Id = i, Name = "item " + i }).ToArray();
        context.AttachRange(items.AsEnumerable());
        items[0].Data = [1];
        items[1].Data = [1];
        context.Remove(items[2]);
        context.Remove(items[3]);

        var ex = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => SaveAsync(context, async));

        Assert.Same(items[1], Assert.Single(ex.Entries).Entity);

        // The server stopped at the check; then the same rows in a transaction of EF Core, which finds the conflict.
        Assert.Equal(["batch: check", "batch: ROLLBACK"], server.Requests[0][^2..]);
        Assert.Equal("BEGIN", server.Requests[1][0]);
        Assert.Equal(["ROLLBACK"], server.Requests[2]);
        Assert.Equal(3, server.Requests.Count);
    }

    private static Item[] Change(TestContext context, int count)
    {
        var items = Enumerable.Range(1, count).Select(i => new Item { Id = i, Name = "item " + i }).ToArray();
        context.AttachRange(items.AsEnumerable());
        foreach (var item in items)
        {
            item.Data = [1];
        }

        return items;
    }

    private sealed class IgnoreConflicts : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(
            ConcurrencyExceptionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            => new(InterceptionResult.Suppress());
    }

    [Fact]
    public async Task A_conflict_that_the_application_ignores_still_saves_the_other_rows()
    {
        var server = new FakeServer { MatchesNothing = "item 2" };
        await using var context = CreateContext(server, interceptor: new IgnoreConflicts());
        Change(context, 3);

        await context.SaveChangesAsync();

        Assert.Equal(["COMMIT"], server.Requests[^1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_row_that_is_back_the_second_time_is_saved(bool async)
    {
        var server = new FakeServer { MatchesNothing = "item 2", AfterRequest = s => s.MatchesNothing = null };
        await using var context = CreateContext(server);
        Change(context, 3);

        Assert.Equal(3, await SaveAsync(context, async));

        Assert.Equal(3, server.Requests.Count);
        Assert.Equal(["COMMIT"], server.Requests[^1]);
        Assert.Null(context.Database.CurrentTransaction);
    }

    private sealed class WatchTransactions : DbTransactionInterceptor
    {
        public int Committed { get; private set; }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Committed++;
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("always")]
    [InlineData("transaction interceptor")]
    [InlineData("command interceptor")]
    [InlineData("retries")]
    [InlineData("own transaction")]
    public async Task These_keep_the_transaction_of_EF_Core(string reason)
    {
        var server = new FakeServer();
        var watch = new WatchTransactions();
        await using var context = CreateContext(
            server,
            transactions: reason == "always" ? AutoTransactionBehavior.Always : AutoTransactionBehavior.WhenNeeded,
            interceptor: reason switch
            {
                "transaction interceptor" => watch,
                "command interceptor" => new TaggingInterceptor(extraStatement: null),
                _ => null,
            },
            configure: o =>
            {
                if (reason == "retries")
                {
                    o.EnableRetryOnFailure();
                }
            });
        Add(context, 3);

        if (reason == "own transaction")
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        else
        {
            await context.SaveChangesAsync();
        }

        Assert.Equal("BEGIN", server.Requests[0][0]);
        Assert.Equal(["COMMIT"], server.Requests[^1]);
        Assert.DoesNotContain(server.Requests.SelectMany(r => r), sql => sql is "batch: COMMIT" or "batch: check");
        Assert.Equal(reason == "transaction interceptor" ? 1 : 0, watch.Committed);
    }

    [Fact]
    public async Task Without_a_transaction_the_batch_is_still_one_request()
    {
        var server = new FakeServer();
        await using var context = CreateContext(server, transactions: AutoTransactionBehavior.Never);
        Add(context, 3);

        await context.SaveChangesAsync();

        Assert.Equal(3, Assert.Single(server.Requests).Count);
    }

    private sealed class TaggingInterceptor(string? extraStatement) : DbCommandInterceptor
    {
        public int Commands { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands++;
            command.CommandText = $"-- tag; with a semicolon\n{extraStatement}{command.CommandText}";
            return new(result);
        }
    }

    [Fact]
    public async Task An_interceptor_sees_one_command_and_may_change_its_text()
    {
        var server = new FakeServer();
        var interceptor = new TaggingInterceptor(extraStatement: null);
        await using var context = CreateContext(server, interceptor: interceptor);
        var items = Add(context, 3);

        await context.SaveChangesAsync();

        Assert.Equal(1, interceptor.Commands);
        Assert.StartsWith("batch: -- tag", server.Requests[0][1], StringComparison.Ordinal);
        Assert.Equal([1L, 2L, 3L], items.Select(i => i.Id));
    }

    [Fact]
    public async Task When_an_interceptor_adds_statements_a_failure_reports_every_entity_instead_of_a_wrong_one()
    {
        var server = new FakeServer { FailsOn = "item 2" };
        await using var context = CreateContext(server, interceptor: new TaggingInterceptor("DELETE FROM \"Log\";"));
        Add(context, 3);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

        Assert.Equal(3, ex.Entries.Count);
    }
}
