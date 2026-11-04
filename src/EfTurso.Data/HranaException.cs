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

    public HranaException(string message, int? statusCode, string? responseBody) : base(message)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    /// <summary>
    /// The HTTP status code of the failed request, when the failure was an HTTP-level error
    /// (e.g. 429 Too Many Requests, 503 Service Unavailable). <see langword="null"/> for Hrana
    /// pipeline errors and response-parsing failures, which are never transient.
    /// </summary>
    public int? StatusCode { get; }

    /// <summary>
    /// The complete HTTP response body of a failed request, when there was one. <see cref="Exception.Message"/>
    /// only carries a short, single-line excerpt, because messages end up in logs and the body can be a large
    /// HTML page or contain SQL and data. Read this property only when you really need the whole body, and do not
    /// log it by default.
    /// </summary>
    public string? ResponseBody { get; }
}
