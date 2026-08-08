using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using Turso.Data;
using Turso.EntityFrameworkCore.Storage.Internal;

namespace Turso.EntityFrameworkCore.Tests;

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
        { new IOException("The connection was reset"), true },

        // Timeouts — transient.
        { new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds."), true },
        { new TimeoutException("The operation has timed out."), true },

        // User cancellation — NOT transient.
        { new OperationCanceledException("The user canceled the operation."), false },

        // Hrana pipeline / SQL errors — permanent.
        { new HranaException("Hrana error: no such table: Users"), false },
        { new HranaException("Hrana response contains no results."), false },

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
}
