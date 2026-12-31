using EfTurso.Client;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static EfTurso.Data.SqliteNativeMethods;

namespace EfTurso.Data;

/// <summary>Runs the statements of a <see cref="TursoConnection"/> on a SQLite file, without a server.</summary>
/// <remarks>
/// A statement stops at its timeout or when it is cancelled. SQLite undoes a write it stops, and the whole transaction
/// with it, so nothing is left half done.
/// </remarks>
internal sealed unsafe class SqliteClient : LocalClient
{
    // How many instructions of its virtual machine SQLite runs between two checks of the timeout.
    private const int InstructionsPerCheck = 1000;

    private const string MemoryPath = ":memory:";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private readonly ConnectionHandle _connection;

    public SqliteClient(string path, TursoOpenMode mode, bool foreignKeys)
    {
        var isNew = path != MemoryPath && mode != TursoOpenMode.ReadOnly && new FileInfo(path) is not { Exists: true, Length: > 0 };
        _connection = ConnectionHandle.Open(path, mode);
        try
        {
            fixed (byte* name = "regexp\0"u8)
            {
                Check(sqlite3_create_function_v2(Handle, name, 2, Utf8 | Deterministic, 0, &Regexp, 0, 0, 0));
            }

            // A server enforces them, SQLite as it was compiled.
            Execute(foreignKeys ? "PRAGMA foreign_keys = ON" : "PRAGMA foreign_keys = OFF");
            if (isNew)
            {
                // As on a server: a write does not wait for the connections that read. The mode stays in the file, and that
                // of a file which is already there belongs to the application.
                UseWal();
            }
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    // The change needs the file for itself, and SQLite refuses it at once instead of waiting. The connection that is in the
    // way is normally another one that has just created the same file, and makes the same change.
    private void UseWal()
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                Execute("PRAGMA journal_mode = 'wal'");
                return;
            }
            catch (TursoException ex) when (ex.TransactionBusy)
            {
                if (Stopwatch.GetElapsedTime(started) > BusyTimeout)
                {
                    return; // The file works without it too: a write then waits for the connections that read.
                }

                Thread.Sleep(5);
            }
        }
    }

    protected override string EngineName => "SQLite";

    protected override bool IsClosed => _connection.IsClosed;

    protected override bool Autocommit => sqlite3_get_autocommit(Handle) != 0;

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
    {
        _connection.Watch.Limit = limit; // before preparing it, which reads the schema and can wait too
        try
        {
            return RunPrepared(PrepareSingle(sql), args, namedArgs, wantRows, limit);
        }
        finally
        {
            _connection.Watch.Limit = null;
        }
    }

    protected override void RunScript(string sql, Limit limit)
    {
        _connection.Watch.Limit = limit;
        try
        {
            fixed (byte* text = ToNative(sql))
            {
                var next = text;
                while (Prepare(next, out next) is var statement && (statement != 0 || *next != 0))
                {
                    if (statement != 0)
                    {
                        RunPrepared(statement, null, null, false, limit);
                    }
                }
            }
        }
        finally
        {
            _connection.Watch.Limit = null;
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
            _ = sqlite3_finalize(statement);
        }
    }

    // Takes over the statement.
    private HranaExecuteResult RunPrepared(
        nint statement, IReadOnlyList<HranaValue>? args, IReadOnlyList<NamedArg>? namedArgs, bool wantRows, Limit limit)
    {
        try
        {
            Bind(statement, args, namedArgs);
            limit.Check();

            var (columns, types) = ReadColumns(statement);
            var rows = new List<IReadOnlyList<object?>>();
            var before = sqlite3_total_changes(Handle);
            int status;
            while ((status = sqlite3_step(statement)) == Row)
            {
                if (wantRows)
                {
                    rows.Add(ReadRow(statement, columns.Length));
                }
            }

            if (status != Done)
            {
                Check(status);
            }

            // sqlite3_changes keeps the number of the last write when a statement writes no row.
            var changes = sqlite3_total_changes(Handle) == before ? 0 : sqlite3_changes(Handle);
            return new HranaExecuteResult(columns, types, rows, changes, sqlite3_last_insert_rowid(Handle));
        }
        finally
        {
            _ = sqlite3_finalize(statement);
        }
    }

    // SQLite reads up to a zero, and would silently ignore what follows one inside the text.
    private static byte[] ToNative(string sql)
        => sql.Contains('\0', StringComparison.Ordinal)
            ? throw new TursoException("SQLite error: the SQL contains a zero character.", "SQLITE_ERROR")
            : Encoding.UTF8.GetBytes(sql + '\0');

    // Returns 0 when the text begins with an empty statement: only blanks and comments, or a semicolon.
    private nint Prepare(byte* sql, out byte* tail)
    {
        nint statement = 0;
        byte* end = null;
        Check(sqlite3_prepare_v2(Handle, sql, -1, &statement, &end));
        tail = end;
        return statement;
    }

    private nint PrepareSingle(string sql)
    {
        fixed (byte* text = ToNative(sql))
        {
            var statement = Prepare(text, out var tail);
            if (statement == 0)
            {
                throw new TursoException("SQLite error: the SQL has no statement.", "SQL_NO_STATEMENT");
            }

            if (HasStatement(tail))
            {
                _ = sqlite3_finalize(statement);

                // The code a server uses: TursoCommand then runs the text as a script.
                throw new TursoException("SQLite error: the SQL has several statements.", "SQL_MANY_STATEMENTS");
            }

            return statement;
        }
    }

    // A statement that cannot be prepared, for example because the one before it creates its table, is a statement too.
    private bool HasStatement(byte* sql)
    {
        while (*sql != 0)
        {
            nint statement = 0;
            byte* end = null;
            var status = sqlite3_prepare_v2(Handle, sql, -1, &statement, &end);
            _ = sqlite3_finalize(statement);
            if (status != Ok || statement != 0)
            {
                return true;
            }

            sql = end;
        }

        return false;
    }

    private void Bind(nint statement, IReadOnlyList<HranaValue>? args, IReadOnlyList<NamedArg>? namedArgs)
    {
        var count = sqlite3_bind_parameter_count(statement);
        for (var position = 1; position <= count; position++)
        {
            var name = Marshal.PtrToStringUTF8((nint)sqlite3_bind_parameter_name(statement, position));
            Check(BindValue(statement, position, Find(name, position, args, namedArgs)));
        }
    }

    private static int BindValue(nint statement, int position, HranaValue value)
    {
        switch (value.Type)
        {
            case HranaValue.Kind.Integer:
                return sqlite3_bind_int64(statement, position, value.AsInteger);

            case HranaValue.Kind.Float:
                return sqlite3_bind_double(statement, position, value.AsFloat);

            // An empty array has no address, and SQLite reads a null one as NULL.
            case HranaValue.Kind.Text:
                var utf8 = Encoding.UTF8.GetBytes(value.AsText);
                fixed (byte* text = &MemoryMarshal.GetArrayDataReference(utf8.Length == 0 ? [0] : utf8))
                {
                    return sqlite3_bind_text(statement, position, text, utf8.Length, Transient);
                }

            case HranaValue.Kind.Blob:
                var bytes = value.AsBlob;
                fixed (byte* blob = &MemoryMarshal.GetArrayDataReference(bytes.Length == 0 ? [0] : bytes))
                {
                    return sqlite3_bind_blob(statement, position, blob, bytes.Length, Transient);
                }

            default:
                return sqlite3_bind_null(statement, position);
        }
    }

    private static (string[] Names, string?[] Types) ReadColumns(nint statement)
    {
        var count = sqlite3_column_count(statement);
        var names = new string[count];
        var types = new string?[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = Marshal.PtrToStringUTF8((nint)sqlite3_column_name(statement, i)) ?? string.Empty;
            types[i] = Marshal.PtrToStringUTF8((nint)sqlite3_column_decltype(statement, i));
        }

        return (names, types);
    }

    private static object?[] ReadRow(nint statement, int columns)
    {
        var row = new object?[columns];
        for (var i = 0; i < columns; i++)
        {
            // The pointer is asked before the length, as the documentation of SQLite prescribes.
            row[i] = sqlite3_column_type(statement, i) switch
            {
                1 => sqlite3_column_int64(statement, i),
                2 => sqlite3_column_double(statement, i),
                3 => ReadText(sqlite3_column_text(statement, i), sqlite3_column_bytes(statement, i)),
                4 => new ReadOnlySpan<byte>(sqlite3_column_blob(statement, i), sqlite3_column_bytes(statement, i)).ToArray(),
                _ => DBNull.Value,
            };
        }

        return row;
    }

    private static string ReadText(byte* text, int length) => Encoding.UTF8.GetString(new ReadOnlySpan<byte>(text, length));

    // ---- errors

    private void Check(int status)
    {
        if (status == Ok)
        {
            return;
        }

        // Throw what the caller expects of a cancellation or of a timeout. A wait for another connection that reaches the
        // timeout stays SQLITE_BUSY, which says why.
        switch (status & 0xFF)
        {
            case Busy:
                _connection.Watch.Limit?.ThrowIfCancelled();
                break;

            case Interrupt:
                _connection.Watch.Limit?.Check();
                break;
        }

        throw Error(status);
    }

    private TursoException Error(int status)
        => Error(status, Marshal.PtrToStringUTF8((nint)sqlite3_errmsg(Handle)));

    // The names SQLite gives to its codes. sqld sends SQLITE_CONSTRAINT for every constraint too: the message says which one.
    internal static TursoException Error(int status, string? message)
    {
        var code = (status & 0xFF) switch
        {
            3 => "SQLITE_PERM",
            4 => "SQLITE_ABORT",
            Busy => "SQLITE_BUSY",
            6 => "SQLITE_LOCKED",
            7 => "SQLITE_NOMEM",
            8 => "SQLITE_READONLY",
            Interrupt => "SQLITE_INTERRUPT",
            10 => "SQLITE_IOERR",
            11 => "SQLITE_CORRUPT",
            13 => "SQLITE_FULL",
            14 => "SQLITE_CANTOPEN",
            17 => "SQLITE_SCHEMA",
            18 => "SQLITE_TOOBIG",
            Constraint => "SQLITE_CONSTRAINT",
            20 => "SQLITE_MISMATCH",
            21 => "SQLITE_MISUSE",
            23 => "SQLITE_AUTH",
            25 => "SQLITE_RANGE",
            26 => "SQLITE_NOTADB",
            _ => "SQLITE_ERROR",
        };
        return new TursoException($"SQLite error: {message ?? status.ToString(CultureInfo.InvariantCulture)}", code)
        {
            TransactionBusy = (status & 0xFF) == Busy,
        };
    }

    // ---- called by SQLite: an exception must not leave these methods

    // "text REGEXP pattern" calls regexp(pattern, text). SQLite has the operator, but not the function. A NULL does not
    // match, as on Turso Cloud.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Regexp(nint context, int count, nint* arguments)
    {
        try
        {
            var pattern = sqlite3_value_text(arguments[0]);
            var text = sqlite3_value_text(arguments[1]);
            if (pattern is null || text is null)
            {
                sqlite3_result_int(context, 0);
                return;
            }

            var matches = Regex.IsMatch(
                ReadText(text, sqlite3_value_bytes(arguments[1])),
                ReadText(pattern, sqlite3_value_bytes(arguments[0])),
                RegexOptions.None,
                RegexTimeout);
            sqlite3_result_int(context, matches ? 1 : 0);
        }
#pragma warning disable CA1031 // It becomes the error of the statement.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            var message = Encoding.UTF8.GetBytes(ex.Message + '\0');
            fixed (byte* text = message)
            {
                sqlite3_result_error(context, text, message.Length - 1);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ShouldStop(nint state)
        => GCHandle.FromIntPtr(state).Target is Watcher { Limit.IsOver: true } ? 1 : 0;

    // Another connection writes. SQLite has a wait of its own, but it goes on after a cancellation.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WaitForWriter(nint state, int calls)
    {
        if (GCHandle.FromIntPtr(state).Target is not Watcher watch)
        {
            return 0;
        }

        if (calls == 0)
        {
            watch.WaitStarted = Stopwatch.GetTimestamp();
        }

        if (watch.Limit is { IsOver: true } || Stopwatch.GetElapsedTime(watch.WaitStarted) >= BusyTimeout)
        {
            return 0;
        }

        Thread.Sleep(Math.Min(calls + 1, 25));
        return 1;
    }

    /// <summary>The limit of the statement that is running.</summary>
    private sealed class Watcher
    {
        public Limit? Limit { get; set; }

        public long WaitStarted { get; set; }
    }

    private sealed class ConnectionHandle : SafeHandle
    {
        private GCHandle _watch;

        private ConnectionHandle()
            : base(0, ownsHandle: true)
            => _watch = GCHandle.Alloc(Watch);

        public Watcher Watch { get; } = new();

        public override bool IsInvalid => handle == 0;

        public static ConnectionHandle Open(string path, TursoOpenMode mode)
        {
            var access = mode switch
            {
                TursoOpenMode.ReadOnly => OpenReadOnly,
                TursoOpenMode.ReadWrite => OpenReadWrite,
                _ => OpenReadWrite | OpenCreate,
            };
            var result = new ConnectionHandle();
            nint connection = 0;
            int status;
            fixed (byte* file = Encoding.UTF8.GetBytes(path + '\0'))
            {
                status = sqlite3_open_v2(file, &connection, access | OpenFullMutex | OpenExtendedCodes, null);
            }

            result.SetHandle(connection); // also after an error: SQLite wants it closed
            if (status != Ok)
            {
                var error = Error(status, $"{Marshal.PtrToStringUTF8((nint)sqlite3_errstr(status))}: '{path}'");
                result.Dispose();
                throw error;
            }

            var watch = GCHandle.ToIntPtr(result._watch);
            sqlite3_progress_handler(connection, InstructionsPerCheck, &ShouldStop, watch);
            _ = sqlite3_busy_handler(connection, &WaitForWriter, watch);
            return result;
        }

        protected override bool ReleaseHandle()
        {
            var closed = sqlite3_close_v2(handle) == Ok;
            _watch.Free();
            return closed;
        }
    }
}
