using System.Data;
using System.Data.Common;
using EfTurso.Client;
using EfTurso.Data;
using EfTurso.Database.Data;

// Runs the main paths of EfTurso.Data and EfTurso.Client as a NativeAOT executable (#154). Exit code 0 when everything works.
// EfTurso.Data opens a file; for EfTurso.Client the server is a local sqld: TURSO_LOCAL_URL, or http://localhost:8080.

// Set by the host of a normal .NET program. RuntimeFeature.IsDynamicCodeSupported is no help here: PublishAot makes it
// false for "dotnet run" too.
if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not null)
{
    Console.Error.WriteLine("This is not a NativeAOT build: publish the project and run the published executable.");
    return 2;
}

await CheckFileAsync("SQLite", connectionString => new TursoSqliteDataSource(connectionString));
await CheckFileAsync("Turso Database", connectionString => new TursoDatabaseDataSource(connectionString));
Console.WriteLine("EfTurso.Data works as a NativeAOT executable.");

var url = Environment.GetEnvironmentVariable("TURSO_LOCAL_URL") ?? "http://localhost:8080";
DbProviderFactories.RegisterFactory("EfTurso.Client", TursoFactory.Instance);
await using var connection = DbProviderFactories.GetFactory("EfTurso.Client").CreateConnection()!;
connection.ConnectionString = $"Server={url}";
await connection.OpenAsync();

var table = $"aot_smoke_{Guid.NewGuid():N}";
await ExecuteAsync($"CREATE TABLE {table} (id INTEGER PRIMARY KEY, name TEXT, amount REAL, data BLOB, day TEXT, level INTEGER)");
try
{
    // Parameters of every kind of value, in a transaction.
    var guid = Guid.NewGuid();
    var day = new DateOnly(2026, 12, 28);
    await using (var transaction = await connection.BeginTransactionAsync())
    {
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"INSERT INTO {table} VALUES (@id, @name, @amount, @data, @day, @level)";
        Add(insert, "@id", 1);
        Add(insert, "@name", guid);
        Add(insert, "@amount", 1.5);
        Add(insert, "@data", new byte[] { 1, 2, 3 });
        Add(insert, "@day", day);
        Add(insert, "@level", Level.High);
        Check("rows inserted", 1, await insert.ExecuteNonQueryAsync());
        await transaction.CommitAsync();
    }

    // A batch, and a rolled back transaction.
    await using (var transaction = await connection.BeginTransactionAsync())
    {
        await using var batch = connection.CreateBatch();
        batch.Transaction = transaction;
        for (var id = 2; id <= 3; id++)
        {
            var command = batch.CreateBatchCommand();
            command.CommandText = $"INSERT INTO {table} (id) VALUES ({id})";
            batch.BatchCommands.Add(command);
        }

        Check("rows of the batch", 2, await batch.ExecuteNonQueryAsync());
        await transaction.RollbackAsync();
    }

    Check("GetSchema", 6, connection.GetSchema("Columns", [table]).Rows.Count);

    // Typed reads. GetFieldValue<T> with enums and nullable types is where generic code could be missing.
    await using (var select = connection.CreateCommand())
    {
        select.CommandText = $"SELECT id, name, amount, data, day, level, NULL AS empty_value FROM {table}";
        await using var reader = await select.ExecuteReaderAsync();
        Check("a row", true, await reader.ReadAsync());
        Check("long", 1L, reader.GetInt64(0));
        Check("int?", 1, await reader.GetFieldValueAsync<int?>(0));
        Check("Guid", guid, reader.GetFieldValue<Guid>(1));
        Check("double", 1.5, reader.GetDouble(2));
        Check("decimal", 1.5m, reader.GetFieldValue<decimal>(2));
        Check("byte[]", "010203", Convert.ToHexString(reader.GetFieldValue<byte[]>(3)));
        Check("DateOnly", day, reader.GetFieldValue<DateOnly>(4));
        Check("enum", Level.High, reader.GetFieldValue<Level>(5));
        Check("enum?", Level.High, reader.GetFieldValue<Level?>(5));
        Check("int? of NULL", null, reader.GetFieldValue<int?>(6));
        Check("field type", typeof(long), reader.GetFieldType(0));
        Check("the rolled back rows", false, await reader.ReadAsync());
    }

    // The description of a statement (#158). DataTable.Load itself does not support trimming.
    await using (var described = connection.CreateCommand())
    {
        described.CommandText = $"SELECT id, name FROM {table}";
        await using (var reader = await described.ExecuteReaderAsync(CommandBehavior.SchemaOnly))
        {
            Check("described columns", "id,name", string.Join(",", reader.GetColumnSchema().Select(c => c.ColumnName)));
            Check("described type", typeof(string), reader.GetFieldType(1));
            Check("schema table", typeof(long), reader.GetSchemaTable()!.Rows[0][SchemaTableColumn.DataType]);
            Check("no rows", false, await reader.ReadAsync());
        }
    }

    // The synchronous path, and the error of the server as a typed exception.
    using var count = connection.CreateCommand();
    count.CommandText = $"SELECT count(*) FROM {table}";
    Check("synchronous count", 1L, count.ExecuteScalar());

    try
    {
        await ExecuteAsync($"INSERT INTO {table} (id) VALUES (1)");
        throw new InvalidOperationException("A duplicate key was accepted.");
    }
    catch (HranaException ex)
    {
        Check("error code", true, ex.HranaCode?.StartsWith("SQLITE_CONSTRAINT", StringComparison.Ordinal) == true);
    }
}
finally
{
    await ExecuteAsync($"DROP TABLE {table}");
}

Console.WriteLine("EfTurso.Client works as a NativeAOT executable.");
return 0;

// The native libraries, and the functions that SQLite calls back.
static async Task CheckFileAsync(string engine, Func<string, DbDataSource> create)
{
    var folder = Directory.CreateTempSubdirectory("efturso-aot-");
    try
    {
        await using var source = create($"Data Source={Path.Combine(folder.FullName, "app.db")};Mode=ReadWriteCreate;Guid Format=Blob;DateTime Format=UnixSeconds");
        await using var file = await source.OpenConnectionAsync();
        await using var command = file.CreateCommand();
        command.CommandText = "CREATE TABLE t (id INTEGER PRIMARY KEY, name TEXT); INSERT INTO t VALUES (1, 'Apple'), (2, 'Banana')";
        Check($"{engine}: script on a file", -1, await command.ExecuteNonQueryAsync());
        command.CommandText = "SELECT name FROM t WHERE name REGEXP @pattern";
        Add(command, "@pattern", "^A");
        Check($"{engine}: REGEXP on a file", "Apple", await command.ExecuteScalarAsync());
        command.Parameters.Clear();
        Check($"{engine}: GetSchema on a file", 2, (await file.GetSchemaAsync("Columns", ["t"])).Rows.Count);
        command.CommandText = "SELECT typeof(@id) || typeof(@day)";
        Add(command, "@id", Guid.NewGuid());
        Add(command, "@day", DateTime.UtcNow);
        Check($"{engine}: formats of the connection string", "blobinteger", await command.ExecuteScalarAsync());
        command.Parameters.Clear();
        var functions = (TursoConnection)file;
        functions.CreateFunction("next_level", (Level? level, Guid id) => id == Guid.Empty ? Level.High : level);
        functions.CreateAggregate("total_length", 0m, (decimal total, string name) => total + name.Length);
        functions.CreateCollation("BY_LAST_LETTER", (x, y) => x[^1].CompareTo(y[^1]));
        command.CommandText = "SELECT next_level(NULL, zeroblob(16)) || total_length(name) FROM t";
        Check($"{engine}: function and aggregate on a file", "211.0", await command.ExecuteScalarAsync());
        command.CommandText = "SELECT name FROM t ORDER BY name COLLATE BY_LAST_LETTER LIMIT 1";
        Check($"{engine}: collation on a file", "Banana", await command.ExecuteScalarAsync());
        functions.CreateFunction("broken", () => int.Parse("x", System.Globalization.CultureInfo.InvariantCulture));
        command.CommandText = "SELECT broken()";
        try
        {
            await command.ExecuteScalarAsync();
            throw new InvalidOperationException("The error of a function was lost.");
        }
        catch (TursoException ex)
        {
            Check($"{engine}: error of a function", typeof(FormatException), ex.InnerException?.GetType());
        }

        command.CommandText = "INSERT INTO t VALUES (1, 'again')";
        try
        {
            await command.ExecuteNonQueryAsync();
            throw new InvalidOperationException("A duplicate key was accepted.");
        }
        catch (TursoException ex)
        {
            Check($"{engine}: error code of a file", "SQLITE_CONSTRAINT", ex.SqliteCode);
        }
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

async Task ExecuteAsync(string sql)
{
    await using var command = connection.CreateCommand();
    command.CommandText = sql;
    await command.ExecuteNonQueryAsync();
}

static void Add(DbCommand command, string name, object value)
{
    var parameter = command.CreateParameter();
    parameter.ParameterName = name;
    parameter.Value = value;
    command.Parameters.Add(parameter);
}

static void Check(string what, object? expected, object? actual)
{
    if (!Equals(expected, actual))
    {
        throw new InvalidOperationException($"{what}: expected '{expected}', got '{actual}'.");
    }

    Console.WriteLine($"ok: {what}");
}

internal enum Level
{
    Low = 1,
    High = 2,
}
