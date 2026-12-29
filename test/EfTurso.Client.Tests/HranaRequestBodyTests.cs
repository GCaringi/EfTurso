using System.Data.Common;
using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>
/// The exact text of the requests (#23). They are written straight to UTF-8 bytes, and these tests hold what the server
/// receives: every byte is compared, through the public API, so a change in the way they are written shows here.
/// </summary>
public class HranaRequestBodyTests
{
    private const string Close = """{"type":"close"}""";
    private const string AutocommitCheck = """{"type":"get_autocommit"}""";

    // Answers each request with the results it needs, and keeps the stream open when told to.
    private sealed class Server(string? baton = null) : HttpMessageHandler
    {
        private const string Result = """{"cols":[],"rows":[],"affected_row_count":0,"last_insert_rowid":null}""";

        public List<string> Bodies { get; } = [];

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
            => SendAsync(request, cancellationToken).GetAwaiter().GetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("application/json; charset=utf-8", request.Content!.Headers.ContentType!.ToString());
            var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            Assert.Equal(bytes.Length, request.Content.Headers.ContentLength);
            var body = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            Bodies.Add(body);

            using var json = System.Text.Json.JsonDocument.Parse(body);
            var results = json.RootElement.GetProperty("requests").EnumerateArray().Select(r => r.GetProperty("type").GetString() switch
            {
                "execute" => """{"type":"ok","response":{"type":"execute","result":""" + Result + "}}",
                "batch" => """{"type":"ok","response":{"type":"batch","result":{"step_results":["""
                    + string.Join(",", r.GetProperty("batch").GetProperty("steps").EnumerateArray().Select(_ => Result))
                    + """],"step_errors":["""
                    + string.Join(",", r.GetProperty("batch").GetProperty("steps").EnumerateArray().Select(_ => "null")) + "]}}}",
                "get_autocommit" => """{"type":"ok","response":{"type":"get_autocommit","is_autocommit":false}}""",
                _ => """{"type":"ok","response":{"type":"close"}}""",
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $$"""{"baton":{{(baton is null ? "null" : $"\"{baton}\"")}},"results":[{{string.Join(",", results)}}]}"""),
            };
        }
    }

    private static TursoConnection Open(Server server)
    {
        var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(server)));
        connection.Open();
        return connection;
    }

    private static void Add(DbParameterCollection parameters, string name, object? value)
        => parameters.Add(new TursoParameter { ParameterName = name, Value = value });

    private static string Execute(string sql, string namedArgs = "", bool wantRows = false)
        => """{"type":"execute","stmt":""" + Stmt(sql, namedArgs, wantRows) + "}";

    private static string Stmt(string sql, string namedArgs = "", bool wantRows = false)
        => $$"""{"sql":"{{sql}}","args":[],"named_args":[{{namedArgs}}],"want_rows":{{(wantRows ? "true" : "false")}}}""";

    private static string Request(string? baton, params string[] requests)
        => $$"""{"baton":{{(baton is null ? "null" : $"\"{baton}\"")}},"requests":[{{string.Join(",", requests)}}]}""";

    private static string BodyWith(object? value)
    {
        var server = new Server();
        using var connection = Open(server);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT @p";
        Add(command.Parameters, "@p", value);
        command.ExecuteNonQuery();
        return Assert.Single(server.Bodies);
    }

    public static TheoryData<object?, string> Values => new()
    {
        { null, """{"type":"null"}""" },
        { DBNull.Value, """{"type":"null"}""" },
        { double.NaN, """{"type":"null"}""" },
        { true, """{"type":"integer","value":"1"}""" },
        { 0, """{"type":"integer","value":"0"}""" },
        { long.MaxValue, """{"type":"integer","value":"9223372036854775807"}""" },
        { long.MinValue, """{"type":"integer","value":"-9223372036854775808"}""" },
        { 1.0, """{"type":"float","value":1}""" },
        { -0.1, """{"type":"float","value":-0.1}""" },
        { 0.1f, """{"type":"float","value":0.10000000149011612}""" },
        { double.MaxValue, """{"type":"float","value":1.7976931348623157E+308}""" },
        { double.Epsilon, """{"type":"float","value":5E-324}""" },
        { 12.3400m, """{"type":"text","value":"12.3400"}""" },
        { "", """{"type":"text","value":""}""" },
        { "a+b/c=d 'x' <tag> & é 日本語", """{"type":"text","value":"a+b/c=d 'x' <tag> & é 日本語"}""" },
        { "\"q\" \\ \t\r\n \u0001 \u2028", """{"type":"text","value":"\"q\" \\ \t\r\n \u0001 \u2028"}""" },
        { "😀", """{"type":"text","value":"\uD83D\uDE00"}""" },
        { "half \uD83D pair", """{"type":"text","value":"half \uFFFD pair"}""" },
        { new DateTime(2024, 3, 9, 14, 5, 7), """{"type":"text","value":"2024-03-09 14:05:07"}""" },
        { Array.Empty<byte>(), """{"type":"blob","base64":""}""" },
        { new byte[] { 0xFB, 0xEF, 0xBE, 0xFF, 0xFF, 0xFF }, """{"type":"blob","base64":"++++////"}""" },
        { new byte[] { 1, 2, 3, 4 }, """{"type":"blob","base64":"AQIDBA=="}""" },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void A_parameter_is_written_as_a_Hrana_value(object? value, string expected)
        => Assert.Equal(
            Request(null, Execute("SELECT @p", $$"""{"name":"p","value":{{expected}}}"""), Close),
            BodyWith(value));

    [Fact]
    public void The_texts_of_a_statement_are_escaped()
    {
        var server = new Server();
        using var connection = Open(server);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"a\",\n@città";
        Add(command.Parameters, "@città", 1);
        Add(command.Parameters, "$b", "x");
        command.ExecuteReader().Dispose();

        Assert.Equal(
            Request(null, Execute(
                """SELECT \"a\",\n@città""",
                """{"name":"città","value":{"type":"integer","value":"1"}},{"name":"b","value":{"type":"text","value":"x"}}""",
                wantRows: true), Close),
            Assert.Single(server.Bodies));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_batch_is_a_chain_of_conditional_steps(bool sync)
    {
        var server = new Server();
        await using var connection = Open(server);
        await using var batch = connection.CreateBatch();
        for (var i = 0; i < 3; i++)
        {
            var command = batch.CreateBatchCommand();
            command.CommandText = $"DELETE FROM t WHERE a = @a{i}";
            Add(command.Parameters, $"@a{i}", i);
            batch.BatchCommands.Add(command);
        }

        _ = sync ? batch.ExecuteNonQuery() : await batch.ExecuteNonQueryAsync();

        string Step(int i) => Stmt($"DELETE FROM t WHERE a = @a{i}", $$$"""{"name":"a{{{i}}}","value":{"type":"integer","value":"{{{i}}}"}}""");
        Assert.Equal(
            Request(
                null,
                """{"type":"batch","batch":{"steps":[{"stmt":""" + Step(0)
                + """},{"condition":{"type":"ok","step":0},"stmt":""" + Step(1)
                + """},{"condition":{"type":"ok","step":1},"stmt":""" + Step(2) + "}]}}",
                Close),
            Assert.Single(server.Bodies));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_transaction_adds_BEGIN_the_baton_and_the_autocommit_check(bool sync)
    {
        var server = new Server(baton: "b+/=");
        await using var connection = Open(server);
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM t";
        for (var i = 0; i < 2; i++)
        {
            _ = sync ? command.ExecuteNonQuery() : await command.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();

        Assert.Equal(
            [
                Request(null, Execute("BEGIN"), Execute("DELETE FROM t"), AutocommitCheck),
                Request("b+/=", Execute("DELETE FROM t"), AutocommitCheck),
                Request("b+/=", Execute("COMMIT"), Close),
            ],
            server.Bodies.Take(3));
    }

    [Fact]
    public async Task An_abandoned_transaction_sends_only_a_close()
    {
        var server = new Server(baton: "b1");
        var connection = Open(server);
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM t";
        await command.ExecuteNonQueryAsync();

        await connection.CloseAsync();

        Assert.Equal(Request("b1", Close), server.Bodies[^1]);
    }

    // Large enough to go through several buffers, with characters of 1 to 4 bytes at every position.
    [Fact]
    public void A_large_request_is_complete()
    {
        var text = string.Concat(Enumerable.Repeat("aé€", 100_000));
        var blob = new byte[300_000];
        new Random(1).NextBytes(blob);

        Assert.Contains($$"""{"type":"text","value":"{{text}}"}""", BodyWith(text), StringComparison.Ordinal);
        Assert.Contains($$"""{"type":"blob","base64":"{{Convert.ToBase64String(blob)}}"}""", BodyWith(blob), StringComparison.Ordinal);
    }

    // A refused value must not leave anything behind for the next request, and parallel requests must not share buffers.
    [Fact]
    public async Task Requests_do_not_mix()
    {
        Assert.Throws<NotSupportedException>(() => BodyWith(new Uri("http://localhost")));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                var text = new string((char)('a' + worker), i * 37);
                Assert.Equal(
                    Request(null, Execute("SELECT @p", $$$"""{"name":"p","value":{"type":"text","value":"{{{text}}}"}}"""), Close),
                    BodyWith(text));
            }
        })));
    }
}
