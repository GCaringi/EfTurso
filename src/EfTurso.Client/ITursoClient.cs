namespace EfTurso.Client;

/// <summary>
/// What a <see cref="TursoConnection"/> runs its statements on: a server over HTTP (<see cref="HranaHttpClient"/>), or
/// an engine inside the process (<see cref="LocalClient"/>).
/// </summary>
internal interface ITursoClient : IDisposable, IAsyncDisposable
{
    /// <summary>A transaction is starting; its <c>BEGIN</c> runs with the first statement.</summary>
    void BeginTransactionStream();

    /// <summary>Whether the <c>BEGIN</c> of the current transaction has not run yet.</summary>
    bool BeginPending { get; }

    /// <summary>The transaction is over: committed, rolled back or abandoned.</summary>
    void EndTransactionStream();

    void BeginImmediate(CancellationToken cancellationToken = default);

    Task BeginImmediateAsync(CancellationToken cancellationToken = default);

    HranaExecuteResult ExecuteStmt(
        string sql, IReadOnlyList<HranaValue>? args = null, IReadOnlyList<NamedArg>? namedArgs = null, bool wantRows = false,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    Task<HranaExecuteResult> ExecuteStmtAsync(
        string sql, IReadOnlyList<HranaValue>? args = null, IReadOnlyList<NamedArg>? namedArgs = null, bool wantRows = false,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    /// <summary>Runs every statement, whether the ones before it failed or not.</summary>
    Task<IReadOnlyList<HranaStatementOutcome>> ExecuteBatchAsync(
        IReadOnlyList<HranaBatchStatement> statements, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    /// <summary>Runs the statements up to the first one that fails.</summary>
    IReadOnlyList<HranaExecuteResult> ExecuteChain(
        IReadOnlyList<HranaBatchStatement> statements, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HranaExecuteResult>> ExecuteChainAsync(
        IReadOnlyList<HranaBatchStatement> statements, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    /// <summary>Runs a text with several statements.</summary>
    void ExecuteSequence(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    Task ExecuteSequenceAsync(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    /// <summary>The columns of a statement, which is not run.</summary>
    HranaExecuteResult Describe(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    Task<HranaExecuteResult> DescribeAsync(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    /// <summary>Null when the query cannot be streamed.</summary>
    HranaCursor? OpenCursor(HranaBatchStatement query, TimeSpan? timeout, CancellationTokenSource execution);

    Task<HranaCursor?> OpenCursorAsync(
        HranaBatchStatement query, TimeSpan? timeout, CancellationTokenSource execution, CancellationToken cancellationToken);

    /// <summary>Forgets the state of the session, before a retry.</summary>
    void ResetStream();
}
