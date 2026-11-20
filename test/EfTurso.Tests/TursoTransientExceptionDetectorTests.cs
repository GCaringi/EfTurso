using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using EfTurso.Data;
using EfTurso.Storage.Internal;

namespace EfTurso.Tests;

/// <summary>
/// Classification matrix for <see cref="TursoTransientExceptionDetector"/>: network-level failures,
/// timeouts and HTTP 408/425/429/5xx are transient; Hrana pipeline/SQL errors, auth errors and
/// user cancellation are permanent.
/// </summary>
public class TursoTransientExceptionDetectorTests
{
    public static TheoryData<Exception, bool> ClassificationMatrix => new()
    {
        // Network-level failures — transient.
        { new HttpRequestException("Connection refused"), true },
        { new SocketException((int)SocketError.ConnectionReset), true },

        // Timeouts — transient. HttpClient reports its own timeout as a TaskCanceledException
        // wrapping a TimeoutException.
        { new TaskCanceledException(
            "The request was canceled due to the configured HttpClient.Timeout of 100 seconds.",
            new TimeoutException("The operation was canceled.")), true },
        { new TimeoutException("The operation has timed out."), true },

        // User cancellation — NOT transient. With HttpClient the caller's token also surfaces as a
        // TaskCanceledException, but without an inner TimeoutException.
        { new OperationCanceledException("The user canceled the operation."), false },
        { new TaskCanceledException("A task was canceled."), false },
        { new TaskCanceledException("A task was canceled.", new OperationCanceledException()), false },

        // IOException is too broad (it includes FileNotFoundException); HttpClient wraps network
        // I/O failures in HttpRequestException, which is already transient.
        { new IOException("The connection was reset"), false },
        { new FileNotFoundException("missing"), false },

        // Hrana pipeline / SQL errors — permanent.
        { new HranaException("Hrana error: no such table: Users"), false },
        { new HranaException("Hrana response contains no results."), false },
        { new HranaException("Hrana error: UNIQUE constraint failed", "SQLITE_CONSTRAINT"), false },

        // Anything else — permanent.
        { new InvalidOperationException("Sequence contains no elements."), false },
        { new FormatException("Input string was not in a correct format."), false },
    };

    [Theory]
    [MemberData(nameof(ClassificationMatrix))]
    public void Classifies_transient_vs_permanent(Exception exception, bool expected)
        => Assert.Equal(expected, TursoTransientExceptionDetector.ShouldRetryOn(exception));

    [Theory]
    [InlineData(408, true)] // Request Timeout
    [InlineData(425, true)] // Too Early
    [InlineData(429, true)] // Too Many Requests
    [InlineData(500, true)] // Internal Server Error
    [InlineData(502, true)] // Bad Gateway
    [InlineData(503, true)] // Service Unavailable
    [InlineData(504, true)] // Gateway Timeout
    [InlineData(400, false)] // Bad Request
    [InlineData(401, false)] // Unauthorized
    [InlineData(403, false)] // Forbidden
    [InlineData(404, false)] // Not Found
    [InlineData(409, false)] // Conflict
    [InlineData(418, false)] // I'm a teapot
    public void Classifies_http_status_codes(int statusCode, bool expected)
        => Assert.Equal(
            expected,
            TursoTransientExceptionDetector.ShouldRetryOn(new HranaException($"Hrana HTTP {statusCode}: ...", statusCode)));

    // The classification relies on how HttpClient really reports a timeout versus a cancellation by the
    // caller; these two tests pin that behavior down with the real HttpClient.
    private sealed class NeverRespondsHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    [Fact]
    public async Task Real_HttpClient_timeout_is_transient()
    {
        using var client = new HttpClient(new NeverRespondsHandler()) { Timeout = TimeSpan.FromMilliseconds(50) };

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("https://db.example/"));

        Assert.True(TursoTransientExceptionDetector.ShouldRetryOn(ex));
    }

    [Fact]
    public async Task Real_HttpClient_cancellation_by_the_caller_is_not_transient()
    {
        using var client = new HttpClient(new NeverRespondsHandler());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("https://db.example/", cts.Token));

        Assert.False(TursoTransientExceptionDetector.ShouldRetryOn(ex));
    }
}
