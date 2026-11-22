using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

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
        using var http = new HttpClient(handler);
        var options = new DbContextOptionsBuilder()
            .UseTurso("Server=https://db.example;Token=t", o => o.UseHttpClient(http).EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(1)))
            .Options;
        using var context = new TestContext(options);

        var affected = context.Database.CreateExecutionStrategy().Execute(() => context.Database.ExecuteSqlRaw("INSERT INTO t VALUES (1)"));

        Assert.Equal(1, affected);
        Assert.Equal(3, handler.Calls); // two 503 answers, then success
    }

    [Fact]
    public void A_factory_is_called_for_each_connection_and_the_client_survives_the_context()
    {
        var handler = new FlakyHandler(failures: 0);
        using var http = new HttpClient(handler);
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
