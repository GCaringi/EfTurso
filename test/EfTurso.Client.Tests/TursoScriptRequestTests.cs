using System.Net;
using System.Text.Json.Nodes;

namespace EfTurso.Client.Tests;

/// <summary>
/// ExecuteNonQuery with several statements (#153): the server refuses them in an <c>execute</c> request, and the
/// command sends them again as a <c>sequence</c>.
/// </summary>
public class TursoScriptRequestTests
{
    private const string Script = "INSERT INTO t VALUES (1); INSERT INTO t VALUES (2);";
    private const string ManyStatements = "SQL_MANY_STATEMENTS";

    /// <summary>Refuses every execute with one error code, and answers a sequence with success or an error.</summary>
    private sealed class Server(string executeError, string? sequenceError = null, string? baton = null, int delay = 0) : HttpMessageHandler
    {
        public List<JsonNode> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            Requests.Add(body);
            await Task.Delay(delay, cancellationToken);
            var results = body["requests"]!.AsArray().Select(r => (string)r!["type"]! switch
            {
                "execute" when (string)r["stmt"]!["sql"]! is "BEGIN" or "COMMIT"
                    => """{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[],"affected_row_count":0}}}""",
                "execute" => Error(executeError),
                "sequence" => sequenceError is null ? """{"type":"ok","response":{"type":"sequence"}}""" : Error(sequenceError),
                "get_autocommit" => """{"type":"ok","response":{"type":"get_autocommit","is_autocommit":false}}""",
                _ => """{"type":"ok","response":{"type":"close"}}""",
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"baton":{{(baton is null ? "null" : $"\"{baton}\"")}},"results":[{{string.Join(",", results)}}]}"""),
            };
        }

        private static string Error(string code)
            => $$$"""{"type":"error","error":{"message":"refused","code":"{{{code}}}"}}""";
    }

    private static TursoCommand Command(Server server, string sql = Script)
    {
        var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(server)));
        connection.Open();
        return new TursoCommand(sql, connection);
    }

    private static string[] Types(JsonNode request)
        => request["requests"]!.AsArray().Select(r => (string)r!["type"]!).ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Several_statements_are_sent_again_as_a_sequence_and_return_minus_one(bool async)
    {
        var server = new Server(ManyStatements);
        using var command = Command(server);

        Assert.Equal(-1, async ? await command.ExecuteNonQueryAsync() : command.ExecuteNonQuery());

        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(["execute", "close"], Types(server.Requests[0]));
        Assert.Equal(
            """{"baton":null,"requests":[{"type":"sequence","sql":"INSERT INTO t VALUES (1); INSERT INTO t VALUES (2);"},{"type":"close"}]}""",
            server.Requests[1].ToJsonString());
    }

    [Fact]
    public async Task In_a_transaction_the_sequence_stays_on_its_stream()
    {
        var server = new Server(ManyStatements, baton: "b1");
        await using var command = Command(server);
        await using var transaction = await command.Connection!.BeginTransactionAsync();
        command.Transaction = (TursoTransaction)transaction;

        Assert.Equal(-1, await command.ExecuteNonQueryAsync());
        await transaction.CommitAsync();

        Assert.Equal(["execute", "execute", "get_autocommit"], Types(server.Requests[0])); // the BEGIN goes once
        Assert.Equal(["sequence", "get_autocommit"], Types(server.Requests[1]));
        Assert.Equal("b1", (string?)server.Requests[1]["baton"]);
        Assert.Equal(3, server.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Any_other_error_is_not_tried_again(bool async)
    {
        var server = new Server("SQLITE_CONSTRAINT");
        using var command = Command(server);

        var ex = async
            ? await Assert.ThrowsAsync<HranaException>(() => command.ExecuteNonQueryAsync())
            : Assert.Throws<HranaException>(() => command.ExecuteNonQuery());

        Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task With_parameters_or_a_result_the_error_of_the_server_is_kept()
    {
        var server = new Server(ManyStatements);
        await using var command = Command(server);

        // A sequence returns no rows.
        Assert.Equal(ManyStatements, (await Assert.ThrowsAsync<HranaException>(() => command.ExecuteScalarAsync())).HranaCode);
        Assert.Equal(ManyStatements, (await Assert.ThrowsAsync<HranaException>(() => command.ExecuteReaderAsync())).HranaCode);

        // And takes no parameters: they would be ignored.
        command.Parameters.Add(new TursoParameter { ParameterName = "@p", Value = 1 });
        Assert.Equal(ManyStatements, (await Assert.ThrowsAsync<HranaException>(() => command.ExecuteNonQueryAsync())).HranaCode);

        Assert.All(server.Requests, r => Assert.DoesNotContain("sequence", Types(r)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_error_of_the_script_is_reported(bool async)
    {
        var server = new Server(ManyStatements, sequenceError: "SQLITE_CONSTRAINT");
        using var command = Command(server);

        var ex = async
            ? await Assert.ThrowsAsync<HranaException>(() => command.ExecuteNonQueryAsync())
            : Assert.Throws<HranaException>(() => command.ExecuteNonQuery());

        Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task The_command_timeout_covers_both_requests()
    {
        var server = new Server(ManyStatements, delay: 2700); // each request alone is within the limit and the two together are over it, both with more than a second of room for a slow machine
        await using var command = Command(server);
        command.CommandTimeout = 4;

        await Assert.ThrowsAsync<TimeoutException>(() => command.ExecuteNonQueryAsync());

        Assert.Equal(2, server.Requests.Count);
    }
}
