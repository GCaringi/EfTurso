using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.Tests;

/// <summary><c>UseTurso(..., o =&gt; o.UseHttpClient(...))</c> (#121).</summary>
public class TursoProvidedHttpClientOptionTests
{
    private const string Ok =
        "{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}}},{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}]}";

    private sealed class FlakyHandler(int failures) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Calls <= failures
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Ok, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class TestContext(DbContextOptions options) : DbContext(options);

    [Fact]
    public void The_context_sends_its_requests_through_the_provided_client_and_the_retries_use_it_too()
    {
        var handler = new FlakyHandler(failures: 2);
        using var http = new HttpClient(new NewStreamHandler(handler));
        var options = new DbContextOptionsBuilder()
            .UseTurso("Server=https://db.example;Token=t", o => o.UseHttpClient(http).EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(1)))
            .Options;
        using var context = new TestContext(options);

        var affected = context.Database.CreateExecutionStrategy().Execute(() => context.Database.ExecuteSqlRaw("INSERT INTO t VALUES (1)"));

        Assert.Equal(1, affected);
        Assert.Equal(3, handler.Calls); // two 503 answers, then success
    }

    // Turso Cloud answers this to the next request of a transaction that was idle for more than 10 seconds (#162).
    private sealed class IdleTransactionHandler : HttpMessageHandler
    {
        private const string Exec =
            "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}}}";

        private const string Closed = "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}";

        private const string RolledBack =
            "{\"type\":\"error\",\"error\":{\"message\":\"interactive transaction was rolled back\",\"code\":\"SQLITE_BUSY\"}}";

        private static string Autocommit(bool lost)
            => $"{{\"type\":\"ok\",\"response\":{{\"type\":\"get_autocommit\",\"is_autocommit\":{(lost ? "true" : "false")}}}}}";

        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var requests = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["requests"]!.AsArray();
            var sql = requests.Where(r => r!["stmt"] is not null).Select(r => r!["stmt"]!["sql"]!.GetValue<string>()).ToList();
            Requests.Add(string.Join(" | ", sql));

            var lost = Requests.Count == 2;
            var baton = lost || sql.Contains("COMMIT") ? "null" : "\"b\"";
            var results = string.Join(",", requests.Select(r => r!["type"]!.GetValue<string>() == "close" ? Closed : r["stmt"] is null ? Autocommit(lost) : lost ? RolledBack : Exec));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"baton\":{baton},\"results\":[{results}]}}", Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task A_transaction_rolled_back_for_inactivity_runs_again_from_the_start()
    {
        var handler = new IdleTransactionHandler();
        using var http = new HttpClient(new NewStreamHandler(handler));
        var options = new DbContextOptionsBuilder()
            .UseTurso("Server=https://db.example", o => o.UseHttpClient(http).EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(1)))
            .Options;
        await using var context = new TestContext(options);

        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            await context.Database.ExecuteSqlRawAsync("INSERT 1");
            await context.Database.ExecuteSqlRawAsync("INSERT 2");
            await transaction.CommitAsync();
        });

        Assert.Equal(["BEGIN | INSERT 1", "INSERT 2", "BEGIN | INSERT 1", "INSERT 2", "COMMIT"], handler.Requests);
    }

    [Fact]
    public void A_factory_is_called_for_each_connection_and_the_client_survives_the_context()
    {
        var handler = new FlakyHandler(failures: 0);
        using var http = new HttpClient(new NewStreamHandler(handler));
        var created = 0;
        var options = new DbContextOptionsBuilder()
            .UseTurso("Server=https://db.example", o => o.UseHttpClient(() => { created++; return http; }))
            .Options;

        using (var context = new TestContext(options))
        {
            context.Database.ExecuteSqlRaw("INSERT INTO t VALUES (1)");
        }

        using (var context = new TestContext(options))
        {
            context.Database.ExecuteSqlRaw("INSERT INTO t VALUES (2)");
        }

        Assert.Equal(2, created);
        Assert.Equal(2, handler.Calls);
        Assert.Null(http.BaseAddress); // untouched
    }

    [Fact]
    public void Null_arguments_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new DbContextOptionsBuilder().UseTurso("Server=https://x.example", o => o.UseHttpClient((HttpClient)null!)));
        Assert.Throws<ArgumentNullException>(() => new DbContextOptionsBuilder().UseTurso("Server=https://x.example", o => o.UseHttpClient((Func<HttpClient>)null!)));
    }
}
