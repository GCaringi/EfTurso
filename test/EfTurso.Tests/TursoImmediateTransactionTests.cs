using System.Data;
using System.Net;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.Tests;

/// <summary><c>Database.BeginImmediateTransaction()</c> when the server refuses the lock (#245).</summary>
public class TursoImmediateTransactionTests
{
    /// <summary>Refuses the first BEGIN IMMEDIATE requests with SQLITE_BUSY, then accepts everything.</summary>
    private sealed class BusyServer(int refusals) : HttpMessageHandler
    {
        /// <summary>How many times the lock was asked for. A refused one is followed by the close of its stream.</summary>
        public int Begins { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var begin = (await request.Content!.ReadAsStringAsync(cancellationToken)).Contains("BEGIN IMMEDIATE", StringComparison.Ordinal);
            var refused = begin && ++Begins <= refusals;
            var first = refused
                ? """{"type":"error","error":{"message":"database is locked","code":"SQLITE_BUSY"}}"""
                : """{"type":"ok","response":{"type":"execute","result":{"cols":[],"rows":[],"affected_row_count":0,"last_insert_rowid":null}}}""";
            var second = $$$"""{"type":"ok","response":{"type":"get_autocommit","is_autocommit":{{{(refused ? "true" : "false")}}}}}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"baton":"b","results":[{{first}},{{second}}]}"""),
            };
        }
    }

    private sealed class BusyContext(BusyServer server, bool retry) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso("Server=https://db.example", o =>
            {
                o.UseHttpClient(new HttpClient(new NewStreamHandler(server)));
                if (retry)
                {
                    o.EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(1));
                }
            });
    }

    private sealed class SqliteContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseSqlite("Data Source=:memory:");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refused_lock_reaches_the_application_and_the_connection_is_closed(bool async)
    {
        var server = new BusyServer(1);
        using var context = new BusyContext(server, retry: false);

        var error = async
            ? await Assert.ThrowsAsync<HranaException>(() => context.Database.BeginImmediateTransactionAsync())
            : Assert.Throws<HranaException>(() => context.Database.BeginImmediateTransaction());

        Assert.Equal("SQLITE_BUSY", error.HranaCode);
        Assert.Null(context.Database.CurrentTransaction);
        Assert.Equal(ConnectionState.Closed, context.Database.GetDbConnection().State);
        Assert.Equal(1, server.Begins);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_retry_strategy_asks_for_the_lock_again(bool async)
    {
        var server = new BusyServer(2);
        using var context = new BusyContext(server, retry: true);

        var transaction = async ? await context.Database.BeginImmediateTransactionAsync() : context.Database.BeginImmediateTransaction();

        Assert.Same(transaction, context.Database.CurrentTransaction);
        Assert.Equal(3, server.Begins);
    }

    [Fact]
    public void Another_provider_is_refused()
    {
        using var context = new SqliteContext();
        Assert.Contains("UseTurso", Assert.Throws<InvalidOperationException>(() => context.Database.BeginImmediateTransaction()).Message, StringComparison.Ordinal);
    }
}
