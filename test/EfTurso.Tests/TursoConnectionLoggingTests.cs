using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EfTurso.Tests;

/// <summary>
/// EF Core writes <c>DbConnection.DataSource</c> and <c>Database</c> to its connection log events,
/// so the auth token must never reach any log message.
/// </summary>
public class TursoConnectionLoggingTests
{
    private const string Token = "secret-jwt-token";

    private sealed class LoggingContext(DbContextOptions<LoggingContext> options) : DbContext(options);

    [Fact]
    public void OpeningAConnection_NeverLogsTheToken()
    {
        var logs = new List<string>();
        var options = new DbContextOptionsBuilder<LoggingContext>()
            .UseTurso($"Server=https://db-org.turso.io;Token={Token}")
            .LogTo(logs.Add, LogLevel.Trace)
            .EnableSensitiveDataLogging()
            .Options;

        using (var context = new LoggingContext(options))
        {
            context.Database.OpenConnection();
            context.Database.CloseConnection();
        }

        Assert.Contains(logs, l => l.Contains("db-org.turso.io"));
        Assert.DoesNotContain(logs, l => l.Contains(Token));
    }
}
