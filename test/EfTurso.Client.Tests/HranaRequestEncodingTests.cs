using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>
/// How values are written in the JSON of a request (#182). The server cannot read the base64 of a BLOB when it contains
/// an escape sequence, and the default encoder of System.Text.Json writes <c>+</c> as <c>\u002B</c>.
/// </summary>
public class HranaRequestEncodingTests
{
    // The base64 of these bytes is made of "+" and "/" only.
    private static readonly byte[] PlusAndSlash = [0xFB, 0xEF, 0xBE, 0xFF, 0xFF, 0xFF];

    private const string SpecialText = "a+b/c=d \"quoted\" 'single' back\\slash <tag> & \t\r\n \u0001 \u2028 é 日本語 😀";

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("application/json; charset=utf-8", request.Content!.Headers.ContentType!.ToString());
            Bodies.Add(Encoding.UTF8.GetString(await request.Content.ReadAsByteArrayAsync(cancellationToken)));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"baton\":null,\"results\":[{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[]}}}]}"),
            };
        }
    }

    private static TursoCommand Command(TursoConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        var command = (TursoCommand)connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(new TursoParameter { ParameterName = name, Value = value });
        }

        return command;
    }

    [Fact]
    public void Base64_is_written_without_escape_sequences()
    {
        var handler = new RecordingHandler();
        using var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(handler)));
        connection.Open();
        using var command = Command(connection, "SELECT @b", ("@b", PlusAndSlash));

        command.ExecuteNonQuery();

        Assert.Contains("\"base64\":\"++++////\"", Assert.Single(handler.Bodies), StringComparison.Ordinal);
    }

    [Fact]
    public void A_text_with_special_characters_is_still_valid_JSON()
    {
        var handler = new RecordingHandler();
        using var connection = new TursoConnection("Server=https://db.example", new HttpClient(new NewStreamHandler(handler)));
        connection.Open();
        using var command = Command(connection, "SELECT @t", ("@t", SpecialText));

        command.ExecuteNonQuery();

        var argument = JsonNode.Parse(Assert.Single(handler.Bodies))!["requests"]![0]!["stmt"]!["named_args"]![0]!;
        Assert.Equal(SpecialText, argument["value"]!["value"]!.GetValue<string>());
    }

    [TursoFact]
    public async Task Blobs_of_any_content_make_the_round_trip()
    {
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        var everyByte = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

        foreach (var blob in new[] { [], PlusAndSlash, everyByte, RandomNumberGenerator.GetBytes(100_000) })
        {
            await using var command = Command(connection, "SELECT @b", ("@b", blob));
            Assert.Equal(blob, Assert.IsType<byte[]>(await command.ExecuteScalarAsync()));
        }
    }

    [TursoFact]
    public async Task A_text_with_special_characters_makes_the_round_trip()
    {
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        await using var command = Command(connection, "SELECT @t", ("@t", SpecialText));

        Assert.Equal(SpecialText, await command.ExecuteScalarAsync());
    }
}
