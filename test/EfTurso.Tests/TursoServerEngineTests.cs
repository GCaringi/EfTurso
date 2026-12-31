using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.Tests;

/// <summary>
/// The provider says which engine the server runs (#330): <c>UseTursoDatabase</c> has the foreign keys turned on, and
/// <c>UseTurso</c> sends nothing more than the statement, because libSQL enforces them by itself.
/// </summary>
public class TursoServerEngineTests
{
    private const string Pragma = "PRAGMA foreign_keys";

    private const string Result =
        "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}}}";

    private const string Closed = "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}";

    private sealed class Server : HttpMessageHandler
    {
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var results = Body.Contains(Pragma, StringComparison.Ordinal) ? $"{Result},{Result},{Closed}" : $"{Result},{Closed}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"baton\":null,\"results\":[{results}]}}", Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class TestContext(DbContextOptions options) : DbContext(options);

    [Theory]
    [InlineData("connection string")]
    [InlineData("closed connection")]
    [InlineData("open connection")]
    public void Only_UseTursoDatabase_turns_the_foreign_keys_on(string how)
    {
        var server = new Server();
        using var http = new HttpClient(server);
        using var connection = new TursoConnection("Server=https://db.example", http);
        if (how == "open connection")
        {
            connection.Open();
        }

        var builder = new DbContextOptionsBuilder();
        var options = how == "connection string"
            ? builder.UseTurso("Server=https://db.example", o => o.UseHttpClient(http)).Options
            : builder.UseTurso(connection).Options;
        using var context = new TestContext(options);

        Assert.Equal(1, context.Database.ExecuteSqlRaw("INSERT INTO t VALUES (1)"));

#if TURSO_DATABASE
        Assert.Contains(Pragma + "=ON", server.Body, StringComparison.Ordinal);
#else
        Assert.DoesNotContain(Pragma, server.Body, StringComparison.Ordinal);
#endif
    }
}
