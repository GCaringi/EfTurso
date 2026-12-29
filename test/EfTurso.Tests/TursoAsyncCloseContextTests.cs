using System.Data;
using System.Net;
using System.Text;
using EfTurso.Client;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.Tests;

/// <summary>The asynchronous close of EF Core reaches the one of <see cref="TursoConnection"/> (#146).</summary>
public class TursoAsyncCloseContextTests
{
    private const string Exec =
        "{\"type\":\"ok\",\"response\":{\"type\":\"execute\",\"result\":{\"cols\":[],\"rows\":[],\"affected_row_count\":1,\"last_insert_rowid\":null}}}";

    private const string OpenStream =
        "{\"baton\":\"open\",\"results\":[" + Exec + "," + Exec + ",{\"type\":\"ok\",\"response\":{\"type\":\"get_autocommit\",\"is_autocommit\":false}}]}";

    // The first request opens a stream; the close waits until the test lets the server answer.
    private sealed class HeldCloseHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public TaskCompletionSource Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (++Calls > 1)
            {
                await Answer.Task.WaitAsync(cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(OpenStream, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class TestContext(DbContextOptions options) : DbContext(options);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_or_disposing_the_context_asynchronously_does_not_block(bool dispose)
    {
        var handler = new HeldCloseHandler();
        using var http = new HttpClient(handler);
        var context = new TestContext(new DbContextOptionsBuilder().UseTurso("Server=https://db.example", o => o.UseHttpClient(http)).Options);
        await context.Database.OpenConnectionAsync();
        var connection = (TursoConnection)context.Database.GetDbConnection();

        // A transaction EF Core does not know, so nothing ends it before the connection is closed.
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = await connection.BeginTransactionAsync();
            command.CommandText = "INSERT INTO t VALUES (1)";
            await command.ExecuteNonQueryAsync();
        }

        var closing = dispose ? context.DisposeAsync().AsTask() : context.Database.CloseConnectionAsync();

        Assert.False(closing.IsCompleted);
        handler.Answer.SetResult();
        await closing;
        Assert.Equal(2, handler.Calls);
        Assert.Equal(ConnectionState.Closed, connection.State);
        await context.DisposeAsync();
    }
}
