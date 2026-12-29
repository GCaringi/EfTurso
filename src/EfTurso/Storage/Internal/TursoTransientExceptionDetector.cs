using System.Net.Sockets;

#if TURSO_DATABASE
namespace EfTurso.Database.Storage.Internal;
#else
namespace EfTurso.Storage.Internal;
#endif

/// <summary>
/// Classifies exceptions thrown by the Turso Hrana-over-HTTP layer as transient (safe to retry)
/// or permanent. Mirrors <c>SqliteTransientExceptionDetector</c>/<c>SqlServerTransientExceptionDetector</c>
/// from the upstream providers.
///
/// Transient: network-level failures (DNS, refused, reset, TLS), HTTP timeouts, and the HTTP
/// statuses 408/425/429/5xx, and a transaction that has to run again (<see cref="TursoException.IsTransient"/>).
/// Permanent: the other Hrana pipeline/SQL errors (no status code), auth errors
/// (401/403), malformed requests (400/404) and user-initiated cancellation.
/// </summary>
/// <remarks>
/// Retrying is not free of risk: if a timeout or a connection loss hits a <c>COMMIT</c>, the server may have
/// committed already, and a retry of a non-idempotent write can then duplicate it.
/// </remarks>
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

            // HttpClient reports its own timeout as a TaskCanceledException whose inner exception is a
            // TimeoutException: retry it. A cancellation requested by the caller's token is also a
            // TaskCanceledException (or an OperationCanceledException), but without that inner exception:
            // it must never be retried, since it is what the caller asked for.
            TaskCanceledException { InnerException: TimeoutException } => true,
            OperationCanceledException => false,
            TimeoutException => true,

            // HTTP-level failures with specific statuses, and a transaction the server rolled back for inactivity or refused because of another writer.
            TursoException tursoException => tursoException.IsTransient,

            // Anything else is permanent.
            _ => false,
        };
}
