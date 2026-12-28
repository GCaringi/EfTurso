using System.Data.Common;

namespace EfTurso.Data;

/// <summary>
/// Thrown when the Hrana server reports an error (HTTP status or pipeline error result).
/// </summary>
/// <remarks>
/// Derives from <see cref="DbException"/>, the type ADO.NET consumers (Dapper, EF Core, user code) catch for
/// provider errors. <see cref="StatusCode"/> describes an HTTP-level failure, <see cref="HranaCode"/> a SQL
/// error reported by the server (for example <c>SQLITE_CONSTRAINT</c>); at most one of the two is set.
/// </remarks>
public sealed class HranaException : DbException
{
    internal HranaException(string message, Exception innerException) : base(message, innerException)
    {
    }

    /// <summary>Creates an exception for a failure that has neither an HTTP status nor a Hrana error code.</summary>
    public HranaException(string message) : base(message)
    {
    }

    /// <summary>Creates an exception for an HTTP-level failure.</summary>
    public HranaException(string message, int? statusCode) : base(message)
        => StatusCode = statusCode;

    /// <summary>Creates an exception for an HTTP-level failure and keeps the full response body.</summary>
    public HranaException(string message, int? statusCode, string? responseBody) : base(message)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    /// <summary>
    /// Creates an exception for an HTTP-level failure, keeps the full response body and the delay the server asked
    /// for with a <c>Retry-After</c> header.
    /// </summary>
    public HranaException(string message, int? statusCode, string? responseBody, TimeSpan? retryAfter) : base(message)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
        RetryAfter = retryAfter is { } delay && delay > TimeSpan.Zero ? delay : null;
    }

    /// <summary>Creates an exception for an error reported by the server for a statement.</summary>
    public HranaException(string message, string? hranaCode) : base(message)
        => HranaCode = hranaCode;

    /// <summary>
    /// The HTTP status code of the failed request, when the failure was an HTTP-level error
    /// (e.g. 429 Too Many Requests, 503 Service Unavailable). <see langword="null"/> for Hrana
    /// pipeline errors and response-parsing failures.
    /// </summary>
    public int? StatusCode { get; }

    /// <summary>
    /// The error code the server returned for a failed statement (the <c>error.code</c> field of the
    /// pipeline result), for example <c>SQLITE_CONSTRAINT</c> or <c>SQLITE_ERROR</c>. It is what tells a
    /// constraint violation from a syntax error. <see langword="null"/> for HTTP-level failures, for
    /// responses that do not carry a code and for older servers.
    /// </summary>
    public string? HranaCode { get; }

    /// <summary>
    /// The complete HTTP response body of a failed request, when there was one. <see cref="Exception.Message"/>
    /// only carries a short, single-line excerpt, because messages end up in logs and the body can be a large
    /// HTML page or contain SQL and data. Read this property only when you really need the whole body, and do not
    /// log it by default.
    /// </summary>
    public string? ResponseBody { get; }

    /// <summary>
    /// How long the server asked the client to wait before retrying (the <c>Retry-After</c> header, as seconds or
    /// as a date), for example with a 429 or a 503. <see langword="null"/> when there was no usable header.
    /// <c>TursoRetryingExecutionStrategy</c> waits at least this long.
    /// </summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>
    /// Which statement of a batch failed, and how many the batch had; <see langword="null"/> for a single statement
    /// and when the server rejected the batch as a whole. EF Core gets from it the entity that caused the error (#143).
    /// </summary>
    internal (int Index, int Count)? FailedStatement { get; init; }

    /// <summary>
    /// The server had already rolled back the open transaction when the request arrived, because it was idle for too
    /// long (#162). Set by the client, which knows whether a transaction was open: the same code or status means
    /// something else outside one.
    /// </summary>
    internal bool TransactionRolledBack { get; init; }

    /// <summary>
    /// The server refused a statement of a transaction, or its <c>BEGIN IMMEDIATE</c>, because of another connection that
    /// writes (#245). The statement did not run and the transaction can be rolled back, so running the whole transaction
    /// again is safe. Set by the client, which knows that the transaction is still open.
    /// </summary>
    internal bool TransactionBusy { get; init; }

    /// <summary>The answer to a query read with <c>Streaming=true</c> ended before the last row (#145).</summary>
    internal bool Interrupted { get; init; }

    /// <summary>
    /// Whether retrying the operation can succeed: true for the HTTP statuses 408, 425, 429 and 5xx, for the result of
    /// a query with <c>Streaming=true</c> that was interrupted, and for two cases in which a
    /// transaction has to run again from the start: the server rolled it back because it was idle for too long (more than
    /// 10 seconds between two requests on Turso Cloud), or refused one of its statements because another connection
    /// writes (<c>SQLITE_BUSY</c>, "database is locked"). Repeating only the statement does not help. Any other SQL error reported by the server
    /// (<see cref="HranaCode"/>), authentication errors and malformed requests are permanent.
    /// </summary>
    public override bool IsTransient
        => TransactionRolledBack || TransactionBusy || Interrupted || StatusCode is 408 or 425 or 429 or (>= 500 and <= 599);
}
