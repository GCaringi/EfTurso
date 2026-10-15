namespace EfTurso.Data;

/// <summary>
/// Thrown when the Hrana server reports an error (HTTP status or pipeline error result).
/// </summary>
public sealed class HranaException : Exception
{
    public HranaException(string message) : base(message)
    {
    }

    public HranaException(string message, int? statusCode) : base(message)
        => StatusCode = statusCode;

    /// <summary>
    /// The HTTP status code of the failed request, when the failure was an HTTP-level error
    /// (e.g. 429 Too Many Requests, 503 Service Unavailable). <see langword="null"/> for Hrana
    /// pipeline errors and response-parsing failures, which are never transient.
    /// </summary>
    public int? StatusCode { get; }
}
