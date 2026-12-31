using System.Runtime.InteropServices;

namespace EfTurso.Data;

/// <summary>The functions of the SQLite library (<c>sqlite3.h</c>) that <see cref="SqliteClient"/> calls.</summary>
internal static unsafe partial class SqliteNativeMethods
{
    private const string Library = "e_sqlite3";

    public const int Ok = 0;
    public const int Busy = 5;
    public const int Interrupt = 9;
    public const int Constraint = 19;
    public const int Row = 100;
    public const int Done = 101;

    public const int OpenReadOnly = 0x1;
    public const int OpenReadWrite = 0x2;
    public const int OpenCreate = 0x4;
    public const int OpenFullMutex = 0x10000;
    public const int OpenExtendedCodes = 0x2000000;

    public const int Utf8 = 1;
    public const int Deterministic = 0x800;

    /// <summary>Tells SQLite to copy a value before the call returns.</summary>
    public static readonly nint Transient = -1;

    [LibraryImport(Library)]
    public static partial int sqlite3_open_v2(byte* path, nint* connection, int flags, byte* vfs);

    [LibraryImport(Library)]
    public static partial int sqlite3_close_v2(nint connection);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_errmsg(nint connection);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_errstr(int code);

    [LibraryImport(Library)]
    public static partial int sqlite3_busy_handler(nint connection, delegate* unmanaged[Cdecl]<nint, int, int> handler, nint state);

    [LibraryImport(Library)]
    public static partial void sqlite3_progress_handler(
        nint connection, int instructions, delegate* unmanaged[Cdecl]<nint, int> handler, nint state);

    [LibraryImport(Library)]
    public static partial int sqlite3_create_function_v2(
        nint connection, byte* name, int arguments, int flags, nint state,
        delegate* unmanaged[Cdecl]<nint, int, nint*, void> function,
        delegate* unmanaged[Cdecl]<nint, int, nint*, void> step,
        delegate* unmanaged[Cdecl]<nint, void> final,
        nint destroy);

    [LibraryImport(Library)]
    public static partial int sqlite3_create_collation_v2(
        nint connection, byte* name, int encoding, nint state,
        delegate* unmanaged[Cdecl]<nint, int, byte*, int, byte*, int> compare, nint destroy);

    [LibraryImport(Library)]
    public static partial nint sqlite3_user_data(nint context);

    [LibraryImport(Library)]
    public static partial nint* sqlite3_aggregate_context(nint context, int bytes);

    [LibraryImport(Library)]
    public static partial int sqlite3_get_autocommit(nint connection);

    [LibraryImport(Library)]
    public static partial int sqlite3_changes(nint connection);

    [LibraryImport(Library)]
    public static partial int sqlite3_total_changes(nint connection);

    [LibraryImport(Library)]
    public static partial long sqlite3_last_insert_rowid(nint connection);

    [LibraryImport(Library)]
    public static partial int sqlite3_prepare_v2(nint connection, byte* sql, int length, nint* statement, byte** tail);

    [LibraryImport(Library)]
    public static partial int sqlite3_step(nint statement);

    [LibraryImport(Library)]
    public static partial int sqlite3_finalize(nint statement);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_parameter_count(nint statement);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_bind_parameter_name(nint statement, int position);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_null(nint statement, int position);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_int64(nint statement, int position, long value);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_double(nint statement, int position, double value);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_text(nint statement, int position, byte* value, int length, nint destroy);

    [LibraryImport(Library)]
    public static partial int sqlite3_bind_blob(nint statement, int position, byte* value, int length, nint destroy);

    [LibraryImport(Library)]
    public static partial int sqlite3_column_count(nint statement);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_column_name(nint statement, int column);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_column_decltype(nint statement, int column);

    [LibraryImport(Library)]
    public static partial int sqlite3_column_type(nint statement, int column);

    [LibraryImport(Library)]
    public static partial long sqlite3_column_int64(nint statement, int column);

    [LibraryImport(Library)]
    public static partial double sqlite3_column_double(nint statement, int column);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_column_text(nint statement, int column);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_column_blob(nint statement, int column);

    [LibraryImport(Library)]
    public static partial int sqlite3_column_bytes(nint statement, int column);

    [LibraryImport(Library)]
    public static partial int sqlite3_value_type(nint value);

    [LibraryImport(Library)]
    public static partial long sqlite3_value_int64(nint value);

    [LibraryImport(Library)]
    public static partial double sqlite3_value_double(nint value);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_value_blob(nint value);

    [LibraryImport(Library)]
    public static partial byte* sqlite3_value_text(nint value);

    [LibraryImport(Library)]
    public static partial int sqlite3_value_bytes(nint value);

    [LibraryImport(Library)]
    public static partial void sqlite3_result_int(nint context, int value);

    [LibraryImport(Library)]
    public static partial void sqlite3_result_null(nint context);

    [LibraryImport(Library)]
    public static partial void sqlite3_result_int64(nint context, long value);

    [LibraryImport(Library)]
    public static partial void sqlite3_result_double(nint context, double value);

    [LibraryImport(Library)]
    public static partial void sqlite3_result_text(nint context, byte* value, int length, nint destroy);

    [LibraryImport(Library)]
    public static partial void sqlite3_result_blob(nint context, byte* value, int length, nint destroy);

    [LibraryImport(Library)]
    public static partial void sqlite3_result_error(nint context, byte* message, int length);
}
