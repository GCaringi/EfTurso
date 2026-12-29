using System.Runtime.InteropServices;

namespace EfTurso.Database.Data;

/// <summary>The status codes of <c>turso.h</c>.</summary>
internal enum TursoStatus
{
    Ok = 0,
    Done = 1,
    Row = 2,
    Io = 3,
    Busy = 4,
    Interrupt = 5,
    BusySnapshot = 6,
    Error = 127,
    Misuse = 128,
    Constraint = 129,
    ReadOnly = 130,
    DatabaseFull = 131,
    NotADatabase = 132,
    Corrupt = 133,
    IoError = 134,
}

internal enum TursoValueKind
{
    Unknown = 0,
    Integer = 1,
    Real = 2,
    Text = 3,
    Blob = 4,
    Null = 5,
}

/// <summary><c>turso_database_config_t</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct TursoDatabaseConfig
{
    public ulong AsyncIo;
    public byte* Path;
    public byte* ExperimentalFeatures;
    public byte* Vfs;
    public byte* EncryptionCipher;
    public byte* EncryptionHexKey;
    public void* PageCodec;
    public uint OpenFlags;
}

/// <summary>
/// The C interface of the engine (<c>turso.h</c>), at the version of the
/// <c>Turso.Data.Native</c> package. Check it again when that version changes.
/// </summary>
internal static unsafe partial class TursoDatabaseNativeMethods
{
    private const string Library = "turso_sdk_kit";

    [LibraryImport(Library)]
    public static partial byte* turso_version();

    [LibraryImport(Library)]
    public static partial TursoStatus turso_database_new(TursoDatabaseConfig* config, nint* database, byte** error);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_database_open(nint database, byte** error);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_database_connect(nint database, nint* connection, byte** error);

    [LibraryImport(Library)]
    public static partial void turso_database_deinit(nint database);

    [LibraryImport(Library)]
    public static partial void turso_connection_set_busy_timeout_ms(nint connection, long milliseconds);

    [LibraryImport(Library)]
    public static partial byte turso_connection_get_autocommit(nint connection);

    [LibraryImport(Library)]
    public static partial long turso_connection_last_insert_rowid(nint connection);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_connection_prepare_first(nint connection, byte* sql, nint* statement, nuint* tail, byte** error);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_connection_close(nint connection, byte** error);

    [LibraryImport(Library)]
    public static partial void turso_connection_deinit(nint connection);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_statement_step(nint statement, byte** error);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_statement_finalize(nint statement, byte** error);

    [LibraryImport(Library)]
    public static partial void turso_statement_deinit(nint statement);

    [LibraryImport(Library)]
    public static partial long turso_statement_n_change(nint statement);

    [LibraryImport(Library)]
    public static partial long turso_statement_column_count(nint statement);

    [LibraryImport(Library)]
    public static partial byte* turso_statement_column_name(nint statement, nuint index);

    [LibraryImport(Library)]
    public static partial byte* turso_statement_column_decltype(nint statement, nuint index);

    [LibraryImport(Library)]
    public static partial TursoValueKind turso_statement_row_value_kind(nint statement, nuint index);

    [LibraryImport(Library)]
    public static partial long turso_statement_row_value_bytes_count(nint statement, nuint index);

    [LibraryImport(Library)]
    public static partial byte* turso_statement_row_value_bytes_ptr(nint statement, nuint index);

    [LibraryImport(Library)]
    public static partial long turso_statement_row_value_int(nint statement, nuint index);

    [LibraryImport(Library)]
    public static partial double turso_statement_row_value_double(nint statement, nuint index);

    [LibraryImport(Library)]
    public static partial long turso_statement_parameters_count(nint statement);

    [LibraryImport(Library)]
    public static partial byte* turso_statement_parameter_name(nint statement, long index);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_statement_bind_positional_null(nint statement, nuint position);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_statement_bind_positional_int(nint statement, nuint position, long value);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_statement_bind_positional_double(nint statement, nuint position, double value);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_statement_bind_positional_text(nint statement, nuint position, byte* text, nuint length);

    [LibraryImport(Library)]
    public static partial TursoStatus turso_statement_bind_positional_blob(nint statement, nuint position, byte* blob, nuint length);

    [LibraryImport(Library)]
    public static partial void turso_str_deinit(byte* text);

    /// <summary>Reads a string that the engine allocated, and frees it.</summary>
    public static string? TakeString(byte* text)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8((nint)text);
        }
        finally
        {
            turso_str_deinit(text);
        }
    }
}
