using System.Diagnostics.CodeAnalysis;

namespace EfTurso.Client;

/// <summary>
/// Outcome of one statement within a batch: it either succeeded and carries a <see cref="Result"/>, or
/// it failed and carries an <see cref="ErrorMessage"/>, never both. Unlike
/// <see cref="HranaHttpClient.ExecuteStmtAsync"/>, a batch never throws for a per-statement SQL error:
/// the whole batch runs to completion (Hrana does not abort the pipeline early) and every statement
/// gets its own outcome to inspect. Create instances with <see cref="Success"/> or <see cref="Failure"/>.
/// </summary>
internal sealed class HranaStatementOutcome
{
    private HranaStatementOutcome(HranaExecuteResult? result, string? errorMessage, string? hranaCode)
    {
        Result = result;
        ErrorMessage = errorMessage;
        HranaCode = hranaCode;
    }

    /// <summary>True when the statement failed; <see cref="ErrorMessage"/> is then set and <see cref="Result"/> is null.</summary>
    [MemberNotNullWhen(true, nameof(ErrorMessage))]
    [MemberNotNullWhen(false, nameof(Result))]
    public bool IsError => ErrorMessage is not null;

    /// <summary>Why the statement failed, or null when it succeeded.</summary>
    public string? ErrorMessage { get; }

    /// <summary>The server error code (for example <c>SQLITE_CONSTRAINT</c>) of a failed statement, when it sent one.</summary>
    public string? HranaCode { get; }

    /// <summary>The statement result, or null when it failed.</summary>
    public HranaExecuteResult? Result { get; }

    public static HranaStatementOutcome Success(HranaExecuteResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new HranaStatementOutcome(result, null, null);
    }

    public static HranaStatementOutcome Failure(string errorMessage, string? hranaCode = null)
    {
        ArgumentNullException.ThrowIfNull(errorMessage);
        return new HranaStatementOutcome(null, errorMessage, hranaCode);
    }
}
