using System.Data;
using EfTurso.Client;
using Xunit;

namespace EfTurso.TestInfrastructure;

/// <summary>
/// <c>GetSchema</c> on a database that may have other tables too (#277). The same checks run on a server and on a file of each
/// engine, because the answers of the engines are not the same: Turso Database gives some names in lower case.
/// </summary>
internal static class SchemaChecks
{
    /// <param name="connection">An open connection.</param>
    /// <param name="limited">
    /// For engine 0.8.3 of Turso Database: it keeps the names of the tables in lower case, gives types without
    /// their length, has no generated columns, and with a " in the name of a table it fails, in
    /// <c>CREATE TABLE</c> with <c>AUTOINCREMENT</c> and in the pragma functions.
    /// </param>
    public static async Task RunAsync(TursoConnection connection, bool limited = false)
    {
        var comparer = limited ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var id = Guid.NewGuid().ToString("N")[..8];
        var (blogs, posts, view) = ($"Blo{(limited ? ' ' : '"')}gs_{id}", $"Posts_{id}", $"Names_{id}");
        var quoted = blogs.Replace("\"", "\"\"", StringComparison.Ordinal);

        // In a transaction, so that nothing stays in the database and the query has to be part of it.
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var sql in new[]
        {
            $"""CREATE TABLE "{quoted}" (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name VARCHAR(50) NOT NULL DEFAULT 'x', Kind)""",
            $"""
            CREATE TABLE {posts} (Part INT, Number INT, BlogId INT REFERENCES "{quoted}"(Id) ON DELETE CASCADE, UpPart INT, UpNumber INT,
                Total INT {(limited ? "" : "GENERATED ALWAYS AS (Part + Number) VIRTUAL")},
                PRIMARY KEY (Part, Number), FOREIGN KEY (UpPart, UpNumber) REFERENCES {posts} ON UPDATE SET NULL)
            """,
            $"CREATE UNIQUE INDEX IX_{id} ON {posts} (BlogId DESC, UpPart) WHERE UpPart > 1",
            $"CREATE INDEX IE_{id} ON {posts} (UpPart + 1)",
            $"""CREATE VIEW {view} AS SELECT Id, Name FROM "{quoted}" """,
        })
        {
            await using var command = new TursoCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync();
        }

        await CheckAsync("Tables", [blogs], $"{blogs}|table");
        await CheckAsync("Tables", [view, "VIEW"], $"{view}|view");
        await CheckAsync("Tables", [view, "table"]);
        await CheckAsync("Tables", ["sqlite_sequence"]);
        await CheckAsync(
            "Columns", [blogs],
            $"{blogs}|Id|1|INTEGER|True||True|False",
            $"{blogs}|Name|2|{(limited ? "VARCHAR" : "VARCHAR(50)")}|False|'x'|False|False",
            $"{blogs}|Kind|3||True||False|False");
        await CheckAsync("Columns", [posts.ToUpperInvariant(), "TOTAL"], $"{posts}|Total|6|INT|True||False|{!limited}");
        await CheckAsync("Columns", [posts, "part"], $"{posts}|Part|1|INT|True||True|False");
        Assert.Equal(["Id", "Name"], (await connection.GetSchemaAsync("Columns", [view])).Rows.Cast<DataRow>().Select(r => r["COLUMN_NAME"]));
        await CheckAsync(
            "Indexes", [posts],
            $"{posts}|IE_{id}|False|False|False",
            $"{posts}|IX_{id}|True|False|True",
            $"{posts}|sqlite_autoindex_{posts}_1|True|True|False");
        await CheckAsync("Indexes", [null, $"ix_{id}"], $"{posts}|IX_{id}|True|False|True");
        await CheckAsync(
            "IndexColumns", [posts],
            $"{posts}|IE_{id}||1|False",
            $"{posts}|IX_{id}|BlogId|1|True",
            $"{posts}|IX_{id}|UpPart|2|False",
            $"{posts}|sqlite_autoindex_{posts}_1|Part|1|False",
            $"{posts}|sqlite_autoindex_{posts}_1|Number|2|False");
        await CheckAsync("IndexColumns", [posts, null, "number"], $"{posts}|sqlite_autoindex_{posts}_1|Number|2|False");
        await CheckAsync(
            "ForeignKeys", [posts],
            $"{posts}|FK_{posts}_0|UpPart|1|{posts}|Part|SET NULL|NO ACTION",
            $"{posts}|FK_{posts}_0|UpNumber|2|{posts}|Number|SET NULL|NO ACTION",
            $"{posts}|FK_{posts}_1|BlogId|1|{blogs}|Id|NO ACTION|CASCADE");
        await CheckAsync("ForeignKeys", [posts, $"fk_{posts}_1"], $"{posts}|FK_{posts}_1|BlogId|1|{blogs}|Id|NO ACTION|CASCADE");

        // Without restrictions: the tables of the test are there, those of the engine are not.
        foreach (var collection in new[] { "Tables", "Columns", "Indexes", "IndexColumns", "ForeignKeys" })
        {
            var tables = connection.GetSchema(collection).Rows.Cast<DataRow>().Select(r => (string)r["TABLE_NAME"]).ToHashSet(comparer);
            Assert.Contains(posts, tables);
            Assert.DoesNotContain(tables, t => t.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("libsql_", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("__turso_", StringComparison.OrdinalIgnoreCase));
        }

        await transaction.RollbackAsync();

        async Task CheckAsync(string collection, string?[] restrictions, params string[] expected)
        {
            Assert.Equal(expected, Text(connection.GetSchema(collection, restrictions)), comparer);
            Assert.Equal(expected, Text(await connection.GetSchemaAsync(collection, restrictions)), comparer);
        }
    }

    private static IEnumerable<string> Text(DataTable table)
        => table.Rows.Cast<DataRow>().Select(row => string.Join('|', row.ItemArray));
}
