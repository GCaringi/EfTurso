using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.Tests;

/// <summary>
/// Entity properties of type <see cref="Half"/>, which EF Core maps on SQLite since version 11 (#167). These tests need
/// no server: they check what is sent and how an answer is read. The round trip is in the functional tests.
/// </summary>
public class TursoHalfPropertyTests
{
    private const string Closed = "{\"type\":\"ok\",\"response\":{\"type\":\"close\"}}";

    private sealed class RecordingHandler(string cols, string rows) : HttpMessageHandler
    {
        public List<JsonNode> Statements { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            Statements.Add(body["requests"]![0]!["stmt"]!);
            var json = "{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":" + cols
                + ",\"rows\":" + rows + ",\"affected_row_count\":1,\"last_insert_rowid\":null}}}," + Closed + "]}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Reading
    {
        public int Id { get; set; }
        public Half Value { get; set; }
        public Half? Optional { get; set; }
    }

    private sealed class ReadingContext(HttpClient http) : DbContext
    {
        public DbSet<Reading> Readings => Set<Reading>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso("Server=https://db.example", o => o.UseHttpClient(http));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Reading>().Property(r => r.Id).ValueGeneratedNever();
    }

    [Fact]
    public async Task SaveChanges_sends_a_Half_property_as_a_float()
    {
        var handler = new RecordingHandler("[]", "[]");
        using var http = new HttpClient(new NewStreamHandler(handler));
        await using var context = new ReadingContext(http);
        context.Add(new Reading { Id = 1, Value = (Half)1.5 });

        await context.SaveChangesAsync();

        var values = Assert.Single(handler.Statements)["named_args"]!.AsArray().Select(a => a!["value"]!).ToList();
        Assert.Equal(1.5, Assert.Single(values, v => v["type"]!.GetValue<string>() == "float")["value"]!.GetValue<double>());
        Assert.Single(values, v => v["type"]!.GetValue<string>() == "null"); // Optional
    }

    [Fact]
    public async Task A_query_reads_a_Half_property_and_its_NULL()
    {
        var handler = new RecordingHandler(
            "[{\"name\":\"Id\",\"decltype\":\"INTEGER\"},{\"name\":\"Optional\",\"decltype\":\"REAL\"},{\"name\":\"Value\",\"decltype\":\"REAL\"}]",
            "[[{\"type\":\"integer\",\"value\":\"1\"},{\"type\":\"null\"},{\"type\":\"float\",\"value\":0.5}]]");
        using var http = new HttpClient(new NewStreamHandler(handler));
        await using var context = new ReadingContext(http);

        var reading = await context.Readings.SingleAsync();

        Assert.Equal((Half)0.5, reading.Value);
        Assert.Null(reading.Optional);
    }
}
