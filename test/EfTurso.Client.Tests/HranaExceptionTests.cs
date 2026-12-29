using System.Data.Common;
using System.Net;
using System.Text;

namespace EfTurso.Client.Tests;

/// <summary>
/// <see cref="HranaException"/> is a <see cref="DbException"/>, carries the server error code and knows whether
/// a retry can help (#17).
/// </summary>
public class HranaExceptionTests
{
    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private static HranaHttpClient Client(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(new HttpClient(new NewStreamHandler(new StubHandler(status, body))) { BaseAddress = new Uri("https://db.example") });

    private static string PipelineError(string errorJson)
        => "{\"baton\":null,\"results\":[{\"type\":\"error\",\"error\":" + errorJson + "}]}";

    [Fact]
    public void It_is_a_TursoException_with_the_same_code()
    {
        TursoException error = new HranaException("boom", "SQLITE_CONSTRAINT");

        Assert.Equal("SQLITE_CONSTRAINT", error.SqliteCode);
        Assert.Equal("SQLITE_CONSTRAINT", ((HranaException)error).HranaCode);
        Assert.Null(new HranaException("boom", 503).SqliteCode);
    }

    // The provider of EF Core decides on the base type, so the override must be the one that runs.
    [Fact]
    public void IsTransient_of_the_base_type_is_the_one_of_the_server_error()
    {
        Assert.True(((TursoException)new HranaException("boom", 503)).IsTransient);
        Assert.False(((TursoException)new HranaException("boom", "SQLITE_CONSTRAINT")).IsTransient);
        Assert.False(new TursoException("boom").IsTransient);
    }

    [Fact]
    public void It_is_catchable_as_DbException()
    {
        Assert.IsAssignableFrom<DbException>(new HranaException("boom"));

        var caught = false;
        try
        {
            throw new HranaException("boom");
        }
        catch (DbException)
        {
            caught = true;
        }

        Assert.True(caught);
    }

    [Theory]
    [InlineData(408, true)]
    [InlineData(425, true)]
    [InlineData(429, true)]
    [InlineData(500, true)]
    [InlineData(503, true)]
    [InlineData(599, true)]
    [InlineData(400, false)]
    [InlineData(401, false)]
    [InlineData(403, false)]
    [InlineData(404, false)]
    public void IsTransient_follows_the_http_status(int status, bool expected)
        => Assert.Equal(expected, new HranaException("x", status).IsTransient);

    [Fact]
    public void A_server_reported_sql_error_is_never_transient()
        => Assert.False(new HranaException("Hrana error: busy", "SQLITE_BUSY").IsTransient);

    [Fact]
    public void An_exception_without_status_or_code_is_not_transient()
    {
        var ex = new HranaException("Hrana response contains no results.");

        Assert.False(ex.IsTransient);
        Assert.Null(ex.StatusCode);
        Assert.Null(ex.HranaCode);
    }

    [Fact]
    public async Task The_error_code_of_a_pipeline_error_is_kept()
    {
        using var client = Client(PipelineError("{\"message\":\"UNIQUE constraint failed: t.id\",\"code\":\"SQLITE_CONSTRAINT\"}"));

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("INSERT INTO t VALUES (1)"));

        Assert.Equal("SQLITE_CONSTRAINT", ex.HranaCode);
        Assert.Null(ex.StatusCode);
        Assert.False(ex.IsTransient);
        Assert.Contains("UNIQUE constraint failed", ex.Message);
    }

    [Theory]
    [InlineData("{\"message\":\"no such table: t\"}")]
    [InlineData("{\"message\":\"x\",\"code\":null}")]
    [InlineData("{\"message\":\"x\",\"code\":42}")]
    [InlineData("\"just a string\"")]
    public async Task A_missing_or_malformed_code_gives_a_null_HranaCode(string errorJson)
    {
        using var client = Client(PipelineError(errorJson));

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT * FROM t"));

        Assert.Null(ex.HranaCode);
    }

    [Fact]
    public async Task An_http_failure_has_a_status_and_no_code()
    {
        using var client = Client("{\"error\":\"overloaded\"}", HttpStatusCode.ServiceUnavailable);

        var ex = await Assert.ThrowsAsync<HranaException>(() => client.ExecuteStmtAsync("SELECT 1"));

        Assert.Equal(503, ex.StatusCode);
        Assert.Null(ex.HranaCode);
        Assert.True(ex.IsTransient);
    }

    [Fact]
    public async Task A_batch_outcome_carries_the_code_of_a_failed_statement()
    {
        var body = "{\"baton\":null,\"results\":[{\"type\":\"error\",\"error\":{\"message\":\"near FROM: syntax error\",\"code\":\"SQLITE_ERROR\"}}]}";
        using var client = Client(body);

        var outcomes = await client.ExecuteBatchAsync([new HranaBatchStatement("SELEC 1")]);

        Assert.True(outcomes[0].IsError);
        Assert.Equal("SQLITE_ERROR", outcomes[0].HranaCode);
    }
}
