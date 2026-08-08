using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using Turso.Data;

namespace Turso.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// Classifies exceptions thrown by the Turso Hrana-over-HTTP layer as transient (safe to retry)
/// or permanent. Mirrors <c>SqliteTransientExceptionDetector</c>/<c>SqlServerTransientExceptionDetector</c>
/// from the upstream providers.
///
/// Transient: network-level failures (DNS, refused, reset, TLS), HTTP timeouts, and the HTTP
/// statuses 408/425/429/5xx. Permanent: Hrana pipeline/SQL errors (no status code), auth errors
/// (401/403), malformed requests (400/404) and user-initiated cancellation.
/// </summary>
public static class TursoTransientExceptionDetector
{
    /// <summary>
    /// Whether <paramref name="exception"/> represents a transient failure that a retry can compensate.
    /// </summary>
    public static bool ShouldRetryOn(Exception exception)
        => exception switch
        {
            // Network-level failures: DNS resolution, connection refused/reset, TLS handshake.
            HttpRequestException => true,
            SocketException => true,
            IOException => true,

            // HttpClient's internal timeout (default 100 s) surfaces as TaskCanceledException —
            // retry it. User-initiated cancellation surfaces as a plain OperationCanceledException
            // and falls through to the default (false): never retry user cancellation.
            TaskCanceledException => true,
            TimeoutException => true,

            // HTTP-level failures: only specific statuses are transient.
            HranaException { StatusCode: { } statusCode } => IsTransientHttpStatus(statusCode),

            // Hrana pipeline / SQL errors ("Hrana error: ...") are permanent.
            _ => false,
        };

    private static bool IsTransientHttpStatus(int statusCode)
        => statusCode is 408 or 425 or 429 or >= 500 and <= 599;
}
