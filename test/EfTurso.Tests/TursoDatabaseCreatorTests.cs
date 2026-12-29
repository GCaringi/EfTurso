using System.Net;
using System.Net.Sockets;
using System.Text;
using EfTurso.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.Tests;

/// <summary>
/// <c>Exists</c> checks that the database answers, and the async creator methods are real (#37). Nothing here
/// needs a Turso server: a loopback server answers with the status under test.
/// </summary>
public class TursoDatabaseCreatorTests
{
    private sealed class Ctx(string connectionString) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(connectionString);
    }

    private static IRelationalDatabaseCreator Creator(Ctx context)
        => context.GetService<IRelationalDatabaseCreator>();

    /// <summary>Answers every request with one HTTP status and an empty JSON body.</summary>
    private sealed class StatusServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly int _status;

        public StatusServer(int status)
        {
            _status = status;
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync();
                        _ = Task.Run(() => Serve(client));
                    }
                }
                catch (Exception)
                {
                    // stopped
                }
            });
        }

        public string ConnectionString => $"Server=http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var buffer = new byte[8192];
                var received = new StringBuilder();
                while (!RequestIsComplete(received.ToString()))
                {
                    var read = await stream.ReadAsync(buffer);
                    if (read == 0)
                    {
                        return;
                    }

                    received.Append(Encoding.UTF8.GetString(buffer, 0, read));
                }

                var body = Encoding.UTF8.GetBytes("{}");
                var head = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {_status} Status\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head);
                await stream.WriteAsync(body);
            }
        }

        private static bool RequestIsComplete(string request)
        {
            var headerEnd = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd < 0)
            {
                return false;
            }

            const string marker = "content-length:";
            var at = request.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0 || at > headerEnd)
            {
                return true; // no body
            }

            var lineEnd = request.IndexOf("\r\n", at, StringComparison.Ordinal);
            var length = int.Parse(request.AsSpan(at + marker.Length, lineEnd - at - marker.Length).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            return request.Length - (headerEnd + 4) >= length;
        }

        public void Dispose() => _listener.Stop();
    }

    [Fact]
    public void Exists_is_false_when_the_server_says_the_database_is_not_there()
    {
        using var server = new StatusServer(404);
        using var context = new Ctx(server.ConnectionString);

        Assert.False(Creator(context).Exists());
    }

    [Fact]
    public async Task ExistsAsync_is_false_when_the_server_says_the_database_is_not_there()
    {
        using var server = new StatusServer(404);
        using var context = new Ctx(server.ConnectionString);

        Assert.False(await Creator(context).ExistsAsync());
    }

    [Fact]
    public async Task A_rejected_token_is_an_error_not_a_missing_database()
    {
        using var server = new StatusServer(401);
        using var context = new Ctx(server.ConnectionString);

        var ex = Assert.Throws<HranaException>(() => Creator(context).Exists());
        Assert.Equal(401, ex.StatusCode);
        await Assert.ThrowsAsync<HranaException>(() => Creator(context).ExistsAsync());
    }

    [Fact]
    public async Task An_unreachable_server_is_an_error_for_Exists_and_false_for_CanConnect()
    {
        using var context = new Ctx("Server=http://127.0.0.1:1");

        Assert.ThrowsAny<HttpRequestException>(() => Creator(context).Exists());
        Assert.False(context.Database.CanConnect());
        Assert.False(await context.Database.CanConnectAsync());
    }

    [Fact]
    public async Task EnsureCreated_reports_the_real_failure_when_the_database_cannot_be_reached()
    {
        using var context = new Ctx("Server=http://127.0.0.1:1");

        Assert.ThrowsAny<HttpRequestException>(() => context.Database.EnsureCreated());
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => context.Database.EnsureCreatedAsync());
    }

    [Fact]
    public async Task Create_is_a_no_op_and_Delete_is_not_supported_sync_and_async()
    {
        using var context = new Ctx("Server=http://127.0.0.1:1");
        var creator = Creator(context);

        creator.Create();
        await creator.CreateAsync();
        Assert.Throws<NotSupportedException>(() => creator.Delete());
        await Assert.ThrowsAsync<NotSupportedException>(() => creator.DeleteAsync());
    }
}
