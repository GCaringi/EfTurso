using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>
/// Malformed or truncated server responses must always surface as <see cref="HranaException"/>, never as
/// <see cref="FormatException"/>, <see cref="KeyNotFoundException"/>, <see cref="InvalidOperationException"/> or
/// <see cref="System.Text.Json.JsonException"/>, and a truncated batch must never be read as valid (#30).
/// </summary>
public class HranaResponseParsingTests
{
    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private static HranaHttpClient Client(string body)
        => new(new HttpClient(new NewStreamHandler(new StubHandler(body))) { BaseAddress = new Uri("https://db.example") });

    private static string OkResult(string rows = "[]", string cols = "[]", string extra = "")
        => "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":" + cols + ",\"rows\":" + rows + extra + "}}}";

    private static string Pipeline(params string[] results) => "{\"baton\":null,\"results\":[" + string.Join(",", results) + "]}";

    private static string OneValue(string valueJson) => Pipeline(OkResult(rows: "[[" + valueJson + "]]"));

    private static async Task<HranaException> Fail(string body)
    {
        using var client = Client(body);
        return await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT 1"));
    }

    // ---- result counts -------------------------------------------------------------------------------

    [Fact]
    public async Task A_truncated_batch_is_rejected()
    {
        using var client = Client(Pipeline(OkResult(), OkResult()));

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteBatchAsync(
            [new HranaBatchStatement("SELECT 1"), new HranaBatchStatement("SELECT 2"), new HranaBatchStatement("SELECT 3")]));

        // One more than the statements: the answer to the foreign keys of the new stream.
        Assert.Contains("expected 4", ex.Message);
        Assert.Contains("received 3", ex.Message);
    }

    [Fact]
    public async Task A_batch_with_too_many_results_is_rejected()
    {
        using var client = Client(Pipeline(OkResult(), OkResult()));

        await Assert.ThrowsAsync<HranaException>(() => client.ExecuteBatchAsync([new HranaBatchStatement("SELECT 1")]));
    }

    [Fact]
    public async Task A_complete_batch_returns_one_outcome_per_statement()
    {
        using var client = Client(Pipeline(OkResult(), OkResult()));

        var outcomes = await client.ExecuteBatchAsync([new HranaBatchStatement("SELECT 1"), new HranaBatchStatement("SELECT 2")]);

        Assert.Equal(2, outcomes.Count);
        Assert.All(outcomes, o => Assert.False(o.IsError));
    }

    [Theory]
    [InlineData("{\"baton\":null,\"results\":[]}")]
    [InlineData("{\"baton\":null,\"results\":[{\"type\":\"ok\"},{\"type\":\"ok\"}]}")]
    public async Task A_single_statement_needs_exactly_one_result(string body)
        => await Fail(body);

    // ---- document shape ------------------------------------------------------------------------------

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"baton\":")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("{}")]
    [InlineData("{\"results\":null}")]
    [InlineData("{\"results\":{}}")]
    [InlineData("{\"results\":[42]}")]
    [InlineData("{\"results\":[null]}")]
    public async Task A_malformed_document_is_a_HranaException(string body)
        => await Fail(body);

    [Fact]
    public async Task The_message_never_contains_the_response_body()
    {
        var ex = await Fail("{\"secret\":\"do-not-log-me\", broken");

        Assert.DoesNotContain("do-not-log-me", ex.Message);
        Assert.IsAssignableFrom<System.Text.Json.JsonException>(ex.InnerException);
    }

    [Theory]
    [InlineData("{\"type\":\"ok\"}")]
    [InlineData("{\"type\":\"ok\",\"response\":42}")]
    [InlineData("{\"type\":\"ok\",\"response\":{\"type\":\"execute\"}}")]
    [InlineData("{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":[]}}")]
    [InlineData("{\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[]}}}")]
    [InlineData("{\"type\":\"surprise\"}")]
    public async Task An_entry_that_is_not_an_execute_result_is_a_HranaException(string entry)
        => await Fail(Pipeline(entry));

    // ---- result fields -------------------------------------------------------------------------------

    [Theory]
    [InlineData("\"cols\":{},\"rows\":[]")]
    [InlineData("\"cols\":[],\"rows\":{}")]
    [InlineData("\"cols\":[],\"rows\":[1]")]
    [InlineData("\"cols\":[],\"rows\":[],\"affected_row_count\":\"3\"")]
    [InlineData("\"cols\":[],\"rows\":[],\"affected_row_count\":1.5")]
    [InlineData("\"cols\":[],\"rows\":[],\"last_insert_rowid\":\"abc\"")]
    [InlineData("\"cols\":[],\"rows\":[],\"last_insert_rowid\":7")]
    public async Task A_malformed_result_field_is_a_HranaException(string resultFields)
        => await Fail(Pipeline("{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{" + resultFields + "}}}"));

    [Fact]
    public async Task Well_formed_result_fields_are_parsed()
    {
        using var client = Client(Pipeline(OkResult(
            rows: "[[{\"type\":\"integer\",\"value\":\"9223372036854775807\"}]]",
            cols: "[{\"name\":\"n\",\"decltype\":\"INTEGER\"}]",
            extra: ",\"affected_row_count\":3,\"last_insert_rowid\":\"42\"")));

        var result = await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal(["n"], result.Columns);
        Assert.Equal(["INTEGER"], result.DeclaredTypes);
        Assert.Equal(long.MaxValue, result.Rows[0][0]);
        Assert.Equal(3, result.AffectedRowCount);
        Assert.Equal(42, result.LastInsertRowid);
    }

    [Fact]
    public async Task Null_counters_are_accepted()
    {
        using var client = Client(Pipeline(OkResult(extra: ",\"affected_row_count\":null,\"last_insert_rowid\":null")));

        var result = await client.ExecuteStmtAsync("SELECT 1");

        Assert.Equal(0, result.AffectedRowCount);
        Assert.Null(result.LastInsertRowid);
    }

    // ---- values --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("\"x\"")]
    [InlineData("{}")]
    [InlineData("{\"type\":7}")]
    [InlineData("{\"type\":\"geometry\"}")]
    [InlineData("{\"type\":\"integer\"}")]
    [InlineData("{\"type\":\"integer\",\"value\":\"abc\"}")]
    [InlineData("{\"type\":\"integer\",\"value\":\"\"}")]
    [InlineData("{\"type\":\"integer\",\"value\":1.5}")]
    [InlineData("{\"type\":\"integer\",\"value\":null}")]
    [InlineData("{\"type\":\"float\"}")]
    [InlineData("{\"type\":\"float\",\"value\":\"1.5\"}")]
    [InlineData("{\"type\":\"text\"}")]
    [InlineData("{\"type\":\"text\",\"value\":5}")]
    [InlineData("{\"type\":\"blob\"}")]
    [InlineData("{\"type\":\"blob\",\"base64\":5}")]
    [InlineData("{\"type\":\"blob\",\"base64\":\"@@@@\"}")]
    public async Task A_malformed_value_is_a_HranaException(string valueJson)
        => await Fail(OneValue(valueJson));

    [Fact]
    public async Task An_invalid_base64_blob_keeps_the_FormatException_as_inner_exception()
    {
        var ex = await Fail(OneValue("{\"type\":\"blob\",\"base64\":\"@@@@\"}"));

        Assert.IsType<FormatException>(ex.InnerException);
    }

    [Fact]
    public async Task Valid_values_still_decode()
    {
        using var client = Client(Pipeline(OkResult(rows:
            "[[{\"type\":\"null\"},{\"type\":\"integer\",\"value\":\"-5\"},{\"type\":\"integer\",\"value\":12},"
            + "{\"type\":\"float\",\"value\":1.5},{\"type\":\"text\",\"value\":\"hi\"},{\"type\":\"blob\",\"base64\":\"AQID\"}]]")));

        var row = (await client.ExecuteStmtAsync("SELECT 1")).Rows[0];

        Assert.Equal(DBNull.Value, row[0]);
        Assert.Equal(-5L, row[1]);
        Assert.Equal(12L, row[2]);
        Assert.Equal(1.5, row[3]);
        Assert.Equal("hi", row[4]);
        Assert.Equal(new byte[] { 1, 2, 3 }, row[5]);
    }

    // ---- argument validation -------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ExecuteStmt_rejects_a_blank_sql(string? sql)
    {
        using var client = Client(Pipeline(OkResult()));

        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.ExecuteStmtAsync(sql!));
    }

    [Fact]
    public async Task ExecuteBatch_rejects_null_statements()
    {
        using var client = Client(Pipeline());

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.ExecuteBatchAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.ExecuteBatchAsync([null!]));
    }

    [Fact]
    public async Task ExecuteBatch_rejects_a_blank_sql_before_sending_anything()
    {
        using var client = Client(Pipeline(OkResult(), OkResult()));

        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.ExecuteBatchAsync(
            [new HranaBatchStatement("SELECT 1"), new HranaBatchStatement("  ")]));
    }

    [Fact]
    public async Task ExecuteBatch_with_no_statements_returns_an_empty_list()
    {
        using var client = Client(Pipeline());

        Assert.Empty(await client.ExecuteBatchAsync([]));
    }
}
