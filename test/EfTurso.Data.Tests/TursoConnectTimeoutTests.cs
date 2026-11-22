using System.Net;
using System.Net.Sockets;
using Xunit;

namespace EfTurso.Data.Tests;

/// <summary>The ConnectTimeout connection string option (#5).</summary>
public class TursoConnectTimeoutTests
{
    [Fact]
    public void The_connection_string_sets_the_connect_timeout()
    {
        var builder = new TursoConnectionStringBuilder("Server=https://db.example;ConnectTimeout=5");

        Assert.Equal(5, builder.ConnectTimeout);
        Assert.Null(new TursoConnectionStringBuilder("Server=https://db.example").ConnectTimeout);

        builder.ConnectTimeout = 0;
        Assert.Contains("ConnectTimeout=0", builder.ConnectionString, StringComparison.Ordinal);
        builder.ConnectTimeout = null;
        Assert.DoesNotContain("ConnectTimeout", builder.ConnectionString, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ConnectTimeout=-1")]
    [InlineData("ConnectTimeout=1.5")]
    [InlineData("ConnectTimeout=soon")]
    public void Bad_values_are_rejected_when_the_connection_opens(string option)
    {
        using var connection = new TursoConnection("Server=http://127.0.0.1:1;" + option);

        Assert.Throws<ArgumentException>(connection.Open);
    }

    [Fact]
    public void A_different_connect_timeout_gets_its_own_client()
    {
        const string url = "https://connect-timeout.example";
        var before = HranaHttpClient.SharedClientCountFor(url);

        using var a = new HranaHttpClient(url, "t", connectTimeout: TimeSpan.FromSeconds(5));
        using var b = new HranaHttpClient(url, "t", connectTimeout: TimeSpan.FromSeconds(5));
        using var c = new HranaHttpClient(url, "t");

        Assert.Equal(before + 2, HranaHttpClient.SharedClientCountFor(url));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HranaHttpClient(url, "t", connectTimeout: TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public async Task A_server_that_does_not_accept_the_connection_fails_within_the_connect_timeout()
    {
        // A listener with a full backlog never completes the handshake: connections to it hang.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(backlog: 1);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var fillers = new List<Socket>();
        try
        {
            for (var i = 0; i < 8; i++)
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                fillers.Add(s);
                using var cts = new CancellationTokenSource(200);
                try { await s.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cts.Token); }
                catch (OperationCanceledException) { }
            }

            using var client = new HranaHttpClient("http://127.0.0.1:" + port, null, null, null, TimeSpan.FromSeconds(1));
            var started = DateTime.UtcNow;

            // Reported as a timeout (a TaskCanceledException with a TimeoutException inside, or an HttpRequestException),
            // never as a cancellation the caller asked for: the retrying strategy treats it as transient.
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => client.ExecuteStmtAsync("SELECT 1"));
            Assert.True(ex is HttpRequestException || ex.InnerException is TimeoutException, ex.ToString());

            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        }
        finally
        {
            foreach (var s in fillers)
            {
                s.Dispose();
            }
        }
    }
}
