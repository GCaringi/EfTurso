using System.Runtime.InteropServices;

namespace EfTurso.Database.Data;

/// <summary>
/// A native connection and its share of the native database. The connections of the process to one file share one
/// database, as the engine asks, and the last one closes it; each connection to <c>:memory:</c> has its own.
/// </summary>
internal sealed unsafe class TursoDatabaseHandle : SafeHandle
{
    internal const string Memory = ":memory:";

    private sealed class SharedDatabase
    {
        public nint Handle;
        public int Connections;
        public string? Key;
    }

    // Also the lock for everything below. Opening and closing the same file must not overlap.
    private static readonly Dictionary<string, SharedDatabase> Files =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private SharedDatabase? _database;

    public TursoDatabaseHandle()
        : base(0, ownsHandle: true)
    {
    }

    public override bool IsInvalid => handle == 0;

    /// <summary>The number of files open in the process, for the tests.</summary>
    internal static int OpenFiles
    {
        get
        {
            lock (Files)
            {
                return Files.Count;
            }
        }
    }

    public static TursoDatabaseHandle Open(string path)
    {
        var connection = new TursoDatabaseHandle();
        var key = path == Memory ? null : Path.GetFullPath(path);
        lock (Files)
        {
            SharedDatabase? database = null;
            if (key is null || !Files.TryGetValue(key, out database))
            {
                database = new SharedDatabase { Handle = OpenDatabase(key ?? Memory), Key = key };
                if (key is not null)
                {
                    Files.Add(key, database);
                }
            }

            database.Connections++;
            connection._database = database;

            nint native = 0;
            byte* error = null;
            var status = TursoDatabaseNativeMethods.turso_database_connect(database.Handle, &native, &error);
            if (status != TursoStatus.Ok)
            {
                Release(database);
                connection._database = null;
                throw TursoDatabaseClient.Error(status, TursoDatabaseNativeMethods.TakeString(error));
            }

            connection.SetHandle(native);
        }

        return connection;
    }

    private static nint OpenDatabase(string path)
    {
        var text = Marshal.StringToCoTaskMemUTF8(path);
        try
        {
            var config = new TursoDatabaseConfig { Path = (byte*)text };
            nint database = 0;
            byte* error = null;
            var status = TursoDatabaseNativeMethods.turso_database_new(&config, &database, &error);
            if (status == TursoStatus.Ok)
            {
                status = TursoDatabaseNativeMethods.turso_database_open(database, &error);
                if (status == TursoStatus.Ok)
                {
                    return database;
                }

                TursoDatabaseNativeMethods.turso_database_deinit(database);
            }

            throw TursoDatabaseClient.Error(status, $"cannot open '{path}': {TursoDatabaseNativeMethods.TakeString(error)}");
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    private static void Release(SharedDatabase database)
    {
        if (--database.Connections > 0)
        {
            return;
        }

        if (database.Key is not null)
        {
            Files.Remove(database.Key);
        }

        TursoDatabaseNativeMethods.turso_database_deinit(database.Handle);
    }

    protected override bool ReleaseHandle()
    {
        lock (Files)
        {
            byte* error = null;
            var status = TursoDatabaseNativeMethods.turso_connection_close(handle, &error);
            TursoDatabaseNativeMethods.TakeString(error);
            TursoDatabaseNativeMethods.turso_connection_deinit(handle);
            if (_database is not null)
            {
                Release(_database);
            }

            return status == TursoStatus.Ok;
        }
    }
}
