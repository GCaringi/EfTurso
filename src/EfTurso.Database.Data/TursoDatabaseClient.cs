using EfTurso.Client;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace EfTurso.Database.Data;

/// <summary>
/// Runs the statements of a <see cref="TursoConnection"/> on the engine inside the process.
/// </summary>
/// <remarks>
/// The engine cannot be interrupted: the timeout and the cancellation of a query are checked
/// between two rows, and those of a write only before it starts, so that it is never left half done.
/// </remarks>
internal sealed unsafe class TursoDatabaseClient : LocalClient
{
    private const string ErrorPrefix = "Turso error: ";

    private readonly TursoDatabaseHandle _connection;

    public TursoDatabaseClient(string path, TursoOpenMode mode, bool foreignKeys)
    {
        // The engine creates every file it opens.
        if (mode is TursoOpenMode.ReadOnly or TursoOpenMode.ReadWrite && !File.Exists(path))
        {
            throw new TursoException($"{ErrorPrefix}cannot open '{path}': the file does not exist, and the mode is {mode}.", "SQLITE_CANTOPEN");
        }

        _connection = TursoDatabaseHandle.Open(path);
        try
        {
            // Off on every new connection of this engine, which then accepts rows that refer to nothing.
            Execute(foreignKeys ? "PRAGMA foreign_keys=ON" : "PRAGMA foreign_keys=OFF");
            if (mode == TursoOpenMode.ReadOnly)
            {
                // The connections of the process share one database, so only this one can be limited.
                Execute("PRAGMA query_only=1");
            }
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    protected override string EngineName => "Turso";

    protected override bool IsClosed => _connection.IsClosed;

    protected override bool Autocommit => TursoDatabaseNativeMethods.turso_connection_get_autocommit(Handle) != 0;

    protected override void CloseConnection() => _connection.Dispose();

    private nint Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_connection.IsClosed, this);
            return _connection.DangerousGetHandle();
        }
    }

    protected override HranaExecuteResult Run(
        string sql, IReadOnlyList<HranaValue>? args, IReadOnlyList<NamedArg>? namedArgs, bool wantRows, Limit limit)
        => RunWithCallbacks(sql, () => RunPrepared(PrepareSingle(sql), args, namedArgs, wantRows, SqlStatementSplitter.IsQuery(sql), limit));

    // Takes over the statement.
    private HranaExecuteResult RunPrepared(
        nint statement, IReadOnlyList<HranaValue>? args, IReadOnlyList<NamedArg>? namedArgs, bool wantRows, bool isQuery, Limit limit)
    {
        try
        {
            Bind(statement, args, namedArgs);
            limit.Check();
            TursoDatabaseNativeMethods.turso_connection_set_busy_timeout_ms(
                Handle, (long)Math.Ceiling(Math.Min(BusyTimeout.TotalMilliseconds, limit.Left.TotalMilliseconds)));

            var (columns, types) = ReadColumns(statement);
            var rows = new List<IReadOnlyList<object?>>();
            while (true)
            {
                byte* error = null;
                var status = TursoDatabaseNativeMethods.turso_statement_step(statement, &error);
                if (status == TursoStatus.Done)
                {
                    break;
                }

                if (status != TursoStatus.Row)
                {
                    throw Error(status, TursoDatabaseNativeMethods.TakeString(error));
                }

                if (wantRows)
                {
                    rows.Add(ReadRow(statement, columns.Length));
                }

                if (isQuery)
                {
                    limit.Check();
                }
            }

            var changes = TursoDatabaseNativeMethods.turso_statement_n_change(statement);
            byte* finalizeError = null;
            var finalized = TursoDatabaseNativeMethods.turso_statement_finalize(statement, &finalizeError);
            if (finalized is not (TursoStatus.Done or TursoStatus.Ok))
            {
                throw Error(finalized, TursoDatabaseNativeMethods.TakeString(finalizeError));
            }

            return new HranaExecuteResult(columns, types, rows, changes, TursoDatabaseNativeMethods.turso_connection_last_insert_rowid(Handle));
        }
        finally
        {
            TursoDatabaseNativeMethods.turso_statement_deinit(statement);
        }
    }

    protected override void RunScript(string sql, Limit limit)
    {
        var bytes = ToNative(sql);
        fixed (byte* text = bytes)
        {
            var position = 0;
            while (Prepare(text + position, out var tail) is var statement && statement != 0)
            {
                var one = Encoding.UTF8.GetString(bytes, position, tail);
                position += tail;
                RunWithCallbacks(one, () => RunPrepared(statement, null, null, false, SqlStatementSplitter.IsQuery(one), limit));
            }
        }
    }

    protected override (string[] Names, string?[] Types) ReadColumns(string sql)
    {
        var statement = PrepareSingle(sql);
        try
        {
            return ReadColumns(statement);
        }
        finally
        {
            TursoDatabaseNativeMethods.turso_statement_deinit(statement);
        }
    }

    // The engine reads up to a zero, and would silently ignore what follows one inside the text.
    private static byte[] ToNative(string sql)
    {
        if (sql.Contains('\0', StringComparison.Ordinal))
        {
            throw new TursoException("Turso error: the SQL contains a zero character.", "SQLITE_ERROR");
        }

        return Encoding.UTF8.GetBytes(sql + '\0');
    }

    // Returns 0 when the text has no statement, but only blanks and comments.
    private nint Prepare(byte* sql, out int tail)
    {
        nint statement = 0;
        nuint end = 0;
        byte* error = null;
        var status = TursoDatabaseNativeMethods.turso_connection_prepare_first(Handle, sql, &statement, &end, &error);
        if (status != TursoStatus.Ok)
        {
            throw Error(status, TursoDatabaseNativeMethods.TakeString(error));
        }

        tail = (int)end;
        return statement;
    }

    private nint PrepareSingle(string sql)
    {
        var bytes = ToNative(sql);
        fixed (byte* text = bytes)
        {
            var statement = Prepare(text, out var tail);
            if (statement == 0)
            {
                throw new TursoException("Turso error: the SQL has no statement.", "SQL_NO_STATEMENT");
            }

            if (HasStatement(text + tail, bytes.AsSpan(tail, bytes.Length - tail - 1)))
            {
                TursoDatabaseNativeMethods.turso_statement_deinit(statement);

                // The code a server uses: TursoCommand then runs the text as a script.
                throw new TursoException("Turso error: the SQL has several statements.", "SQL_MANY_STATEMENTS");
            }

            return statement;
        }
    }

    // A statement that cannot be prepared, for example because the one before it creates its table, is a statement too.
    private bool HasStatement(byte* sql, ReadOnlySpan<byte> text)
    {
        if (text.IndexOfAnyExcept(" \t\r\n;"u8) < 0)
        {
            return false;
        }

        nint statement = 0;
        nuint end = 0;
        byte* error = null;
        var status = TursoDatabaseNativeMethods.turso_connection_prepare_first(Handle, sql, &statement, &end, &error);
        TursoDatabaseNativeMethods.TakeString(error);
        if (statement != 0)
        {
            TursoDatabaseNativeMethods.turso_statement_deinit(statement);
        }

        return status != TursoStatus.Ok || statement != 0;
    }

    private static void Bind(nint statement, IReadOnlyList<HranaValue>? args, IReadOnlyList<NamedArg>? namedArgs)
    {
        var count = TursoDatabaseNativeMethods.turso_statement_parameters_count(statement);
        for (var position = 1; position <= count; position++)
        {
            var name = TursoDatabaseNativeMethods.TakeString(TursoDatabaseNativeMethods.turso_statement_parameter_name(statement, position));
            var status = BindValue(statement, (nuint)position, Find(name, position, args, namedArgs));
            if (status != TursoStatus.Ok)
            {
                throw Error(status, $"cannot bind the parameter {name ?? position.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }
        }
    }

    private static TursoStatus BindValue(nint statement, nuint position, HranaValue value)
    {
        switch (value.Type)
        {
            case HranaValue.Kind.Integer:
                return TursoDatabaseNativeMethods.turso_statement_bind_positional_int(statement, position, value.AsInteger);

            case HranaValue.Kind.Float:
                return TursoDatabaseNativeMethods.turso_statement_bind_positional_double(statement, position, value.AsFloat);

            // An empty array has no address, and the engine needs one that is not null.
            case HranaValue.Kind.Text:
                var utf8 = Encoding.UTF8.GetBytes(value.AsText);
                fixed (byte* text = &MemoryMarshal.GetArrayDataReference(utf8.Length == 0 ? [0] : utf8))
                {
                    return TursoDatabaseNativeMethods.turso_statement_bind_positional_text(statement, position, text, (nuint)utf8.Length);
                }

            case HranaValue.Kind.Blob:
                var bytes = value.AsBlob;
                fixed (byte* blob = &MemoryMarshal.GetArrayDataReference(bytes.Length == 0 ? [0] : bytes))
                {
                    return TursoDatabaseNativeMethods.turso_statement_bind_positional_blob(statement, position, blob, (nuint)bytes.Length);
                }

            default:
                return TursoDatabaseNativeMethods.turso_statement_bind_positional_null(statement, position);
        }
    }

    private static (string[] Names, string?[] Types) ReadColumns(nint statement)
    {
        var count = (int)Math.Max(0, TursoDatabaseNativeMethods.turso_statement_column_count(statement));
        var names = new string[count];
        var types = new string?[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = TursoDatabaseNativeMethods.TakeString(TursoDatabaseNativeMethods.turso_statement_column_name(statement, (nuint)i)) ?? string.Empty;
            types[i] = TursoDatabaseNativeMethods.TakeString(TursoDatabaseNativeMethods.turso_statement_column_decltype(statement, (nuint)i));
        }

        return (names, types);
    }

    private static object?[] ReadRow(nint statement, int columns)
    {
        var row = new object?[columns];
        for (var i = 0; i < columns; i++)
        {
            var index = (nuint)i;
            row[i] = TursoDatabaseNativeMethods.turso_statement_row_value_kind(statement, index) switch
            {
                TursoValueKind.Integer => TursoDatabaseNativeMethods.turso_statement_row_value_int(statement, index),
                TursoValueKind.Real => TursoDatabaseNativeMethods.turso_statement_row_value_double(statement, index),
                TursoValueKind.Text => Encoding.UTF8.GetString(ReadBytes(statement, index)),
                TursoValueKind.Blob => ReadBytes(statement, index).ToArray(),
                TursoValueKind.Null => DBNull.Value,
                var kind => throw new TursoException($"Turso error: unknown type of value {kind}."),
            };
        }

        return row;
    }

    private static ReadOnlySpan<byte> ReadBytes(nint statement, nuint index)
        => new(
            TursoDatabaseNativeMethods.turso_statement_row_value_bytes_ptr(statement, index),
            checked((int)Math.Max(0, TursoDatabaseNativeMethods.turso_statement_row_value_bytes_count(statement, index))));

    // ---- functions and collations of the application

    // The names that the engine keeps for itself. They do not change while the process runs.
    private static HashSet<string>? _engineFunctions;

    private static readonly HashSet<string> EngineCollations = new(["BINARY", "NOCASE", "RTRIM"], StringComparer.OrdinalIgnoreCase);

    // The engine accepts these names, but then calls its own function: the wrong result would come without an error.
    private static void CheckIsFree(HashSet<string> engineNames, string name)
    {
        if (engineNames.Contains(name))
        {
            throw new NotSupportedException($"Turso Database has '{name}' already, and does not let an application replace it. Use another name.");
        }
    }

    private HashSet<string> ReadEngineFunctions()
        => Run("SELECT name FROM pragma_function_list WHERE builtin = 1", null, null, true, new Limit(null, CancellationToken.None))
            .Rows.Select(row => (string)row[0]!).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // The engine keeps one function for each name, whatever its number of arguments: the last one registered.
    protected override void RegisterFunction(LocalFunction function, nint context)
    {
        CheckIsFree(_engineFunctions ??= ReadEngineFunctions(), function.Name);
        byte* error = null;
        fixed (byte* name = Encoding.UTF8.GetBytes(function.Name + '\0'))
        {
            Check(
                function.Scalar is not null
                    ? TursoDatabaseNativeMethods.turso_connection_register_scalar_function(
                        Handle, name, function.ArgumentCount, function.IsDeterministic ? (byte)1 : (byte)0, context, &CallFunction, 0, &FreeResult, &error)
                    : TursoDatabaseNativeMethods.turso_connection_register_aggregate_function(
                        Handle, name, function.ArgumentCount, context, &BeginAggregate, &StepAggregate, &FinishAggregate, 0, 0, &FreeResult, &error),
                error);
        }
    }

    protected override void UnregisterFunction(string name, int argumentCount)
    {
        byte* error = null;
        fixed (byte* text = Encoding.UTF8.GetBytes(name + '\0'))
        {
            Check(TursoDatabaseNativeMethods.turso_connection_unregister_function(Handle, text, &error), error);
        }
    }

    protected override void RegisterCollation(string name, nint context)
    {
        CheckIsFree(EngineCollations, name);
        byte* error = null;
        fixed (byte* text = Encoding.UTF8.GetBytes(name + '\0'))
        {
            Check(TursoDatabaseNativeMethods.turso_connection_register_collation(Handle, text, context, &Compare, 0, &error), error);
        }
    }

    protected override void UnregisterCollation(string name)
    {
        byte* error = null;
        fixed (byte* text = Encoding.UTF8.GetBytes(name + '\0'))
        {
            Check(TursoDatabaseNativeMethods.turso_connection_unregister_collation(Handle, text, &error), error);
        }
    }

    private static void Check(TursoStatus status, byte* error)
    {
        var message = TursoDatabaseNativeMethods.TakeString(error);
        if (status != TursoStatus.Ok)
        {
            throw Error(status, message);
        }
    }

    private static object?[] ReadArguments(int count, TursoFunctionValue* arguments)
    {
        var values = new object?[count];
        for (var i = 0; i < count; i++)
        {
            var data = arguments[i].Data;
            values[i] = arguments[i].Kind switch
            {
                TursoFunctionValueKind.Integer => data,
                TursoFunctionValueKind.Float => BitConverter.Int64BitsToDouble(data),
                TursoFunctionValueKind.Text => Encoding.UTF8.GetString(
                    new ReadOnlySpan<byte>(((TursoFunctionText*)data)->Text, checked((int)((TursoFunctionText*)data)->Length))),
                TursoFunctionValueKind.Blob => new ReadOnlySpan<byte>(
                    ((TursoFunctionBlob*)data)->Data, checked((int)((TursoFunctionBlob*)data)->Length)).ToArray(),
                _ => null,
            };
        }

        return values;
    }

    private static TursoFunctionValue ToNative(HranaValue value)
        => value.Type switch
        {
            HranaValue.Kind.Integer => new() { Kind = TursoFunctionValueKind.Integer, Data = value.AsInteger },
            HranaValue.Kind.Float => new() { Kind = TursoFunctionValueKind.Float, Data = BitConverter.DoubleToInt64Bits(value.AsFloat) },
            HranaValue.Kind.Text => ToNative(TursoFunctionValueKind.Text, Encoding.UTF8.GetBytes(value.AsText)),
            HranaValue.Kind.Blob => ToNative(TursoFunctionValueKind.Blob, value.AsBlob),
            _ => default,
        };

    private static TursoFunctionValue ToError(string message) => ToNative(TursoFunctionValueKind.Error, Encoding.UTF8.GetBytes(message));

    // One block of memory with the structures and the bytes after them, which FreeResult frees. An error has two structures.
    private static TursoFunctionValue ToNative(TursoFunctionValueKind kind, byte[] bytes)
    {
        const int errorCode = 14; // TURSO_EXTENSION_RESULT_CUSTOM_ERROR: the one with a message
        var size = kind switch
        {
            TursoFunctionValueKind.Blob => sizeof(TursoFunctionBlob),
            TursoFunctionValueKind.Error => sizeof(TursoFunctionError) + sizeof(TursoFunctionText),
            _ => sizeof(TursoFunctionText),
        };
        var block = (byte*)NativeMemory.Alloc((nuint)size + (nuint)bytes.Length);
        var content = block + size;
        bytes.CopyTo(new Span<byte>(content, bytes.Length));
        switch (kind)
        {
            case TursoFunctionValueKind.Blob:
                *(TursoFunctionBlob*)block = new TursoFunctionBlob { Data = content, Length = (ulong)bytes.Length };
                break;

            case TursoFunctionValueKind.Error:
                var message = (TursoFunctionText*)(block + sizeof(TursoFunctionError));
                *message = new TursoFunctionText { Text = content, Length = (uint)bytes.Length };
                *(TursoFunctionError*)block = new TursoFunctionError { Code = errorCode, Message = message };
                break;

            default:
                *(TursoFunctionText*)block = new TursoFunctionText { Text = content, Length = (uint)bytes.Length };
                break;
        }

        return new TursoFunctionValue { Kind = kind, Data = (long)block };
    }

    // ---- called by the engine: an exception must not leave these methods

    // LocalCallback catches what the application throws. The catch blocks here are for the rest, such as a value too long.
#pragma warning disable CA1031

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static TursoFunctionValue CallFunction(
        nint context, int count, TursoFunctionValue* arguments, nint contextDestructor, nint valueDestructor)
    {
        try
        {
            return LocalCallback.From(context).Call(ReadArguments(count, arguments), out var result) is { } error
                ? ToError(error)
                : ToNative(result);
        }
        catch (Exception ex)
        {
            return ToError(ex.Message);
        }
    }

    // Zero, when it fails, makes the first step fail.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint BeginAggregate(nint context)
    {
        try
        {
            return LocalCallback.From(context).BeginAggregate();
        }
        catch (Exception)
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static TursoFunctionValue StepAggregate(nint context, nint aggregate, int count, TursoFunctionValue* arguments)
    {
        try
        {
            return LocalCallback.From(context).Step(aggregate, ReadArguments(count, arguments)) is { } error ? ToError(error) : default;
        }
        catch (Exception ex)
        {
            return ToError(ex.Message);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static TursoFunctionValue FinishAggregate(nint context, nint aggregate)
    {
        try
        {
            return LocalCallback.From(context).Finish(aggregate, out var result) is { } error ? ToError(error) : ToNative(result);
        }
        catch (Exception ex)
        {
            return ToError(ex.Message);
        }
    }

    // The engine has copied the result.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FreeResult(TursoFunctionValue* result)
    {
        if (result->Kind is TursoFunctionValueKind.Text or TursoFunctionValueKind.Blob or TursoFunctionValueKind.Error)
        {
            NativeMemory.Free((void*)result->Data);
            *result = default;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Compare(nint context, byte* left, nuint leftLength, byte* right, nuint rightLength)
    {
        try
        {
            return LocalCallback.From(context).Compare(
                Encoding.UTF8.GetString(left, checked((int)leftLength)), Encoding.UTF8.GetString(right, checked((int)rightLength)));
        }
        catch (Exception)
        {
            return new ReadOnlySpan<byte>(left, (int)leftLength).SequenceCompareTo(new ReadOnlySpan<byte>(right, (int)rightLength));
        }
    }
#pragma warning restore CA1031

    // The codes are the names SQLite gives them, the same ones a server sends.
    internal static TursoException Error(TursoStatus status, string? message)
    {
        var code = status switch
        {
            TursoStatus.Busy or TursoStatus.BusySnapshot => "SQLITE_BUSY",
            TursoStatus.Interrupt => "SQLITE_INTERRUPT",
            TursoStatus.Misuse => "SQLITE_MISUSE",
            TursoStatus.Constraint => "SQLITE_CONSTRAINT",
            TursoStatus.ReadOnly => "SQLITE_READONLY",
            TursoStatus.DatabaseFull => "SQLITE_FULL",
            TursoStatus.NotADatabase => "SQLITE_NOTADB",
            TursoStatus.Corrupt => "SQLITE_CORRUPT",
            TursoStatus.IoError => "SQLITE_IOERR",
            _ => "SQLITE_ERROR",
        };
        return new TursoException(ErrorPrefix + (message ?? status.ToString()), code)
        {
            TransactionBusy = status is TursoStatus.Busy or TursoStatus.BusySnapshot,
        };
    }
}
