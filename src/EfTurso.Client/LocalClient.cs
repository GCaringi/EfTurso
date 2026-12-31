using System.Diagnostics;

namespace EfTurso.Client;

/// <summary>
/// Runs the statements of a <see cref="TursoConnection"/> on an engine inside the process. This is the part that keeps the
/// contract of <see cref="ITursoClient"/>, such as the transactions and the statements that run together; the calls to the
/// native library are in the derived class.
/// </summary>
/// <remarks>
/// An engine works on the calling thread, so the asynchronous methods complete before they return, as in
/// <c>Microsoft.Data.Sqlite</c>.
/// </remarks>
internal abstract class LocalClient : ITursoClient
{
    /// <summary>How long a statement waits for another connection that writes, unless its own timeout is shorter. As on <c>sqld</c>.</summary>
    internal static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(TursoCommand.DefaultCommandTimeout);

    private static readonly HranaExecuteResult Nothing = new([], [], [], 0, null);

    private readonly Lock _lock = new();
    private bool _inTransaction;

    // ---- the engine

    /// <summary>What the messages of the errors begin with.</summary>
    protected abstract string EngineName { get; }

    protected abstract bool IsClosed { get; }

    /// <summary>Whether no transaction is open on the native connection.</summary>
    protected abstract bool Autocommit { get; }

    /// <summary>Runs a text with one statement; more than one fails with the code <c>SQL_MANY_STATEMENTS</c>.</summary>
    protected abstract HranaExecuteResult Run(
        string sql, IReadOnlyList<HranaValue>? args, IReadOnlyList<NamedArg>? namedArgs, bool wantRows, Limit limit);

    protected abstract void RunScript(string sql, Limit limit);

    /// <summary>The columns of a statement, which is not run.</summary>
    protected abstract (string[] Names, string?[] Types) ReadColumns(string sql);

    protected abstract void CloseConnection();

    protected void Execute(string sql) => Run(sql, null, null, false, new Limit(null, CancellationToken.None));

    // A parameter without a value is NULL, as on a server.
    protected static HranaValue Find(string? name, int position, IReadOnlyList<HranaValue>? args, IReadOnlyList<NamedArg>? namedArgs)
    {
        if (name is { Length: > 1 } && namedArgs is not null)
        {
            var bare = name.AsSpan(1);
            for (var i = 0; i < namedArgs.Count; i++)
            {
                if (bare.SequenceEqual(namedArgs[i].Name))
                {
                    return namedArgs[i].Value;
                }
            }
        }

        return args is not null && position <= args.Count ? args[position - 1] : HranaValue.Null;
    }

    // ---- functions and collations of the application

    // They live as long as they are registered: the native library has only their handle.
    private readonly List<(string Name, int ArgumentCount, LocalCallback Callback)> _functions = [];
    private readonly List<(string Name, LocalCallback Callback)> _collations = [];
    private nint _lastAggregate;

    /// <summary>What a function of the application threw while the current statement ran.</summary>
    internal Exception? CallbackError { get; set; }

    /// <summary>Whether a function of the application is running.</summary>
    internal bool InCallback { get; set; }

    /// <summary>The groups of the current statement that are being aggregated.</summary>
    internal Dictionary<nint, object?> Aggregates { get; } = [];

    internal nint AddAggregate(object? seed)
    {
        Aggregates.Add(++_lastAggregate, seed);
        return _lastAggregate;
    }

    protected abstract void RegisterFunction(LocalFunction function, nint context);

    protected abstract void UnregisterFunction(string name, int argumentCount);

    protected abstract void RegisterCollation(string name, nint context);

    protected abstract void UnregisterCollation(string name);

    /// <summary>Registers a function, in place of one with the same name and number of arguments.</summary>
    public void CreateFunction(LocalFunction function, TursoFormats formats)
    {
        lock (_lock)
        {
            ThrowIfInCallback();
            var callback = new LocalCallback(this, function, formats);
            RegisterFunction(function, callback.Context);
            _functions.RemoveAll(f => IsSame(f.Name, function.Name) && f.ArgumentCount == function.ArgumentCount);
            _functions.Add((function.Name, function.ArgumentCount, callback));
        }
    }

    public void RemoveFunction(string name, int argumentCount)
    {
        lock (_lock)
        {
            ThrowIfInCallback();
            UnregisterFunction(name, argumentCount);
            _functions.RemoveAll(f => IsSame(f.Name, name) && f.ArgumentCount == argumentCount);
        }
    }

    public void CreateCollation(string name, Comparison<string> comparison)
    {
        lock (_lock)
        {
            ThrowIfInCallback();
            var callback = new LocalCallback(this, comparison);
            RegisterCollation(name, callback.Context);
            _collations.RemoveAll(c => IsSame(c.Name, name));
            _collations.Add((name, callback));
        }
    }

    public void RemoveCollation(string name)
    {
        lock (_lock)
        {
            ThrowIfInCallback();
            UnregisterCollation(name);
            _collations.RemoveAll(c => IsSame(c.Name, name));
        }
    }

    // As SQLite compares them.
    internal static bool IsSame(string name, string other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);

    // The native statement that called the function is still running: closing the connection would free it.
    private void ThrowIfInCallback()
    {
        if (InCallback)
        {
            throw new InvalidOperationException("A function or a collation cannot use the connection that is calling it. Use another connection.");
        }
    }

    /// <summary>
    /// Runs one statement, and turns what a function of the application threw into its error. The engines stop at an error of
    /// a function, but not at one of a collation: what such a statement wrote, with an order that is wrong, is undone.
    /// </summary>
    /// <param name="sql">The statement.</param>
    /// <param name="run">What runs it. The native statement must be released when it returns.</param>
    protected HranaExecuteResult RunWithCallbacks(string sql, Func<HranaExecuteResult> run)
    {
        if (_functions.Count == 0 && _collations.Count == 0)
        {
            return run();
        }

        CallbackError = null;
        var ownTransaction = false;
        try
        {
            if (_collations.Count > 0 && Autocommit && SqlStatementSplitter.IsWrite(sql))
            {
                Execute("BEGIN");
                ownTransaction = true;
            }

            var result = run();
            if (CallbackError is { } error)
            {
                CallbackError = null;
                if (!Autocommit)
                {
                    Execute("ROLLBACK");
                }

                throw Failed(error);
            }

            if (ownTransaction)
            {
                Execute("COMMIT");
            }

            return result;
        }
        catch (Exception ex)
        {
            var error = CallbackError;
            CallbackError = null;
            if (ownTransaction && !Autocommit)
            {
                Execute("ROLLBACK");
            }

            if (error is not null && ex is TursoException)
            {
                throw Failed(error);
            }

            throw;
        }
        finally
        {
            Aggregates.Clear();
        }

        TursoException Failed(Exception error) => new($"{EngineName} error: {error.Message}", "SQLITE_ERROR", error);
    }

    // ---- transactions

    public bool BeginPending { get; private set; }

    public void BeginTransactionStream()
    {
        _inTransaction = true;
        BeginPending = true;
    }

    public void EndTransactionStream()
    {
        _inTransaction = false;
        BeginPending = false;
    }

    public void BeginImmediate(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            ThrowIfInCallback();
            Run("BEGIN IMMEDIATE", null, null, false, new Limit(null, cancellationToken));
            _inTransaction = true;
        }
    }

    public Task BeginImmediateAsync(CancellationToken cancellationToken = default)
        => Completed(
            () =>
            {
                BeginImmediate(cancellationToken);
                return true;
            },
            cancellationToken);

    public void ResetStream()
    {
        lock (_lock)
        {
            ThrowIfInCallback();
            EndTransactionStream();
            if (!IsClosed && !Autocommit)
            {
                Execute("ROLLBACK");
            }
        }
    }

    // The statements that follow would be saved one by one.
    private bool TransactionLost => _inTransaction && !BeginPending && Autocommit;

    // Before the statements of the caller: runs the BEGIN that is waiting, or checks that the transaction is still there.
    // The engine can end it by itself, for example with ON CONFLICT ROLLBACK.
    private void EnterTransaction(Limit limit)
    {
        ThrowIfInCallback();
        if (BeginPending)
        {
            Run("BEGIN", null, null, false, limit);
            BeginPending = false;
        }
        else if (TransactionLost)
        {
            throw new InvalidOperationException(
                "The transaction is no longer open, although it was not committed or rolled back through the connection: roll it back and run it again.");
        }
    }

    // After them: a statement that ended the transaction, such as a COMMIT in a script, is reported at once.
    private void CheckTransaction()
    {
        if (TransactionLost)
        {
            throw new TursoException(
                "The statement ended the open transaction, although it was not committed or rolled back through the connection. "
                + "Its changes may have been saved: roll back, then check the data before running it again.");
        }
    }

    // ---- statements

    public HranaExecuteResult ExecuteStmt(
        string sql, IReadOnlyList<HranaValue>? args = null, IReadOnlyList<NamedArg>? namedArgs = null, bool wantRows = false,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        lock (_lock)
        {
            // The transaction is already gone, which is what the caller asks for.
            if (sql == "ROLLBACK" && TransactionLost)
            {
                return Nothing;
            }

            var limit = new Limit(timeout, cancellationToken);
            EnterTransaction(limit);
            var result = Run(sql, args, namedArgs, wantRows, limit);
            if (sql is not ("COMMIT" or "ROLLBACK"))
            {
                CheckTransaction();
            }

            return result;
        }
    }

    public Task<HranaExecuteResult> ExecuteStmtAsync(
        string sql, IReadOnlyList<HranaValue>? args = null, IReadOnlyList<NamedArg>? namedArgs = null, bool wantRows = false,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => Completed(() => ExecuteStmt(sql, args, namedArgs, wantRows, timeout, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<HranaStatementOutcome>> ExecuteBatchAsync(
        IReadOnlyList<HranaBatchStatement> statements, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => Completed<IReadOnlyList<HranaStatementOutcome>>(
            () =>
            {
                lock (_lock)
                {
                    var limit = new Limit(timeout, cancellationToken);
                    EnterTransaction(limit);
                    var outcomes = new List<HranaStatementOutcome>(statements.Count);
                    foreach (var statement in statements)
                    {
                        try
                        {
                            outcomes.Add(HranaStatementOutcome.Success(
                                Run(statement.Sql, statement.Args, statement.NamedArgs, statement.WantRows, limit)));
                            CheckTransaction();
                        }
                        catch (TursoException ex) when (!TransactionLost)
                        {
                            outcomes.Add(HranaStatementOutcome.Failure(ex.Message, ex.SqliteCode));
                        }
                    }

                    return outcomes;
                }
            },
            cancellationToken);

    public IReadOnlyList<HranaExecuteResult> ExecuteChain(
        IReadOnlyList<HranaBatchStatement> statements, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(statements);
        lock (_lock)
        {
            var limit = new Limit(timeout, cancellationToken);
            EnterTransaction(limit);
            var results = new List<HranaExecuteResult>(statements.Count);
            for (var i = 0; i < statements.Count; i++)
            {
                var statement = statements[i];
                try
                {
                    results.Add(Run(statement.Sql, statement.Args, statement.NamedArgs, statement.WantRows, limit));
                }
                catch (TursoException ex)
                {
                    throw new TursoException($"{EngineName} error in statement {i}: {ex.Message.Replace($"{EngineName} error: ", string.Empty, StringComparison.Ordinal)}", ex.SqliteCode, ex.InnerException)
                    {
                        FailedStatement = (i, statements.Count),

                        // Outside a transaction the statements before this one are saved: they must not run twice.
                        TransactionBusy = ex.TransactionBusy && (_inTransaction || i == 0),
                    };
                }
            }

            CheckTransaction();
            return results;
        }
    }

    public Task<IReadOnlyList<HranaExecuteResult>> ExecuteChainAsync(
        IReadOnlyList<HranaBatchStatement> statements, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => Completed(() => ExecuteChain(statements, timeout, cancellationToken), cancellationToken);

    public void ExecuteSequence(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        lock (_lock)
        {
            var limit = new Limit(timeout, cancellationToken);
            EnterTransaction(limit);
            var ownTransaction = Autocommit;
            try
            {
                RunScript(sql, limit);
            }
            catch (Exception ex)
            {
                // A script that began a transaction of its own and did not get to its COMMIT. One that was already open
                // belongs to the caller.
                if (ownTransaction && !Autocommit)
                {
                    Execute("ROLLBACK");
                }

                // What ran before the failure can be saved already, so the retry strategy must not run the script again.
                if (ownTransaction && ex is TursoException { TransactionBusy: true } busy)
                {
                    throw new TursoException(busy.Message, busy.SqliteCode);
                }

                throw;
            }

            CheckTransaction();
        }
    }

    public Task ExecuteSequenceAsync(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => Completed(
            () =>
            {
                ExecuteSequence(sql, timeout, cancellationToken);
                return true;
            },
            cancellationToken);

    public HranaExecuteResult Describe(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        lock (_lock)
        {
            var limit = new Limit(timeout, cancellationToken);
            limit.Check();
            EnterTransaction(limit);
            var (columns, types) = ReadColumns(sql);
            return new HranaExecuteResult(columns, types, [], 0, null);
        }
    }

    public Task<HranaExecuteResult> DescribeAsync(string sql, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => Completed(() => Describe(sql, timeout, cancellationToken), cancellationToken);

    // Streaming=true belongs to the answers of a server.
    public HranaCursor? OpenCursor(HranaBatchStatement query, TimeSpan? timeout, CancellationTokenSource execution) => null;

    public Task<HranaCursor?> OpenCursorAsync(
        HranaBatchStatement query, TimeSpan? timeout, CancellationTokenSource execution, CancellationToken cancellationToken)
        => Task.FromResult<HranaCursor?>(null);

    // The work is done on this thread; a failure goes into the task, where the caller of an async method expects it.
    private static Task<T> Completed<T>(Func<T> work, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        try
        {
            return Task.FromResult(work());
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(ex.CancellationToken);
        }
#pragma warning disable CA1031 // It is not swallowed: it is what the task fails with.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return Task.FromException<T>(ex);
        }
    }

    /// <summary>The timeout and the cancellation of one call.</summary>
    protected readonly struct Limit(TimeSpan? timeout, CancellationToken cancellationToken)
    {
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;

        public TimeSpan Left
            => _timeout == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : _timeout - Stopwatch.GetElapsedTime(_started);

        public bool IsOver => cancellationToken.IsCancellationRequested || Left <= TimeSpan.Zero;

        public void ThrowIfCancelled() => cancellationToken.ThrowIfCancellationRequested();

        public void Check()
        {
            ThrowIfCancelled();
            if (Left <= TimeSpan.Zero)
            {
                throw HranaHttpClient.TimedOut(_timeout, new OperationCanceledException());
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (IsClosed)
            {
                return;
            }

            ThrowIfInCallback();

            // A transaction nobody committed. Closing the connection ends it in any case.
            try
            {
                if (!Autocommit)
                {
                    Execute("ROLLBACK");
                }
            }
            catch (TursoException)
            {
            }

            CloseConnection();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
