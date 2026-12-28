#pragma warning disable EF1001 // the provider's own scaffolding services are internal API

using EfTurso.Design.Internal;
using EfTurso.Scaffolding.Internal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.Extensions.DependencyInjection;
using SQLitePCL;

namespace EfTurso.Tests;

/// <summary>The parts of <c>dotnet ef dbcontext scaffold</c> that need no server (#152).</summary>
public class TursoScaffoldingServicesTests
{
    [Fact]
    public void The_design_time_services_are_the_ones_of_Turso()
    {
        var services = new ServiceCollection();
        new TursoDesignTimeServices().ConfigureDesignTimeServices(services);

        Assert.Equal(typeof(TursoDatabaseModelFactory), Assert.Single(services, d => d.ServiceType == typeof(IDatabaseModelFactory)).ImplementationType);
        Assert.Equal(typeof(TursoCodeGenerator), Assert.Single(services, d => d.ServiceType == typeof(IProviderConfigurationCodeGenerator)).ImplementationType);
    }

    [Theory]
    [InlineData("shop-acme.turso.io", "shop-acme")]
    [InlineData("shop-acme.aws-eu-west-1.turso.io", "shop-acme")]
    [InlineData("localhost", "Main")]
    [InlineData("127.0.0.1", "Main")]
    [InlineData("", "Main")]
    public void The_context_is_named_after_the_database(string host, string name)
        => Assert.Equal(name, TursoDatabaseModelFactory.GetDatabaseName(host));

    /// <summary>
    /// The parser against SQLite itself: each table is created in a real database, and the text SQLite keeps must say
    /// the same as its own function, the one the Sqlite provider uses.
    /// </summary>
    [Theory]
    [InlineData("CREATE TABLE t (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT COLLATE NOCASE, plain TEXT)")]
    [InlineData("CREATE TABLE t (id INTEGER PRIMARY KEY, name TEXT)")]
    [InlineData("create table t(id integer constraint pk primary key desc, b text collate rtrim not null collate nocase)")]
    [InlineData("CREATE TABLE t (id INTEGER, name TEXT, PRIMARY KEY (id AUTOINCREMENT))")]
    [InlineData("CREATE TABLE t (\"the id\" INTEGER, x TEXT COLLATE BINARY, CHECK (x <> ')'), CONSTRAINT pk PRIMARY KEY ([the id] AUTOINCREMENT))")]
    [InlineData("CREATE TABLE t (a TEXT, b TEXT COLLATE NOCASE, PRIMARY KEY (a COLLATE NOCASE, b), UNIQUE (b COLLATE RTRIM))")]
    [InlineData("CREATE TABLE t (a TEXT CHECK (a = 'x' COLLATE NOCASE), b TEXT DEFAULT ('y' COLLATE NOCASE), c TEXT AS (a COLLATE RTRIM) STORED)")]
    [InlineData("CREATE TABLE t (a DECIMAL(10, 2) NOT NULL, b VARCHAR(20) COLLATE NOCASE REFERENCES t (a) ON DELETE CASCADE)")]
    [InlineData("CREATE TABLE t (a TEXT DEFAULT 'COLLATE NOCASE, b (', b TEXT /* COLLATE NOCASE, ( */, c TEXT -- COLLATE RTRIM\n, d TEXT COLLATE \"NOCASE\")")]
    [InlineData("CREATE TABLE t (\"a\"\"b\" TEXT COLLATE NOCASE, [c,d] TEXT COLLATE NOCASE, `e)` TEXT COLLATE RTRIM, 'f' TEXT COLLATE [NOCASE])")]
    [InlineData("CREATE TABLE t (\"COLLATE\" TEXT, \"primary\" TEXT COLLATE NOCASE, \"AUTOINCREMENT\" INTEGER, città TEXT COLLATE NOCASE) STRICT")]
    [InlineData("CREATE TABLE t (id INTEGER PRIMARY KEY ON CONFLICT REPLACE AUTOINCREMENT, untyped COLLATE NOCASE, untyped2)")]
    [InlineData("CREATE TABLE t (a TEXT COLLATE NOCASE PRIMARY KEY, b) WITHOUT ROWID")]
    [InlineData("CREATE TABLE t (a TEXT); ALTER TABLE t ADD COLUMN b TEXT COLLATE NOCASE; ALTER TABLE t RENAME COLUMN a TO \"new, name\"")]
    [InlineData("CREATE TABLE s (a TEXT COLLATE NOCASE); CREATE TABLE t AS SELECT a, 1 AS b FROM s")]
    [InlineData("CREATE TABLE \"t(\" (a TEXT COLLATE NOCASE); ALTER TABLE \"t(\" RENAME TO t")]
    public void Autoincrement_and_collations_are_the_ones_SQLite_reports(string sql)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Execute(sql).Dispose();
        string text;
        using (var reader = Execute("SELECT sql FROM sqlite_master WHERE name = 't'"))
        {
            Assert.True(reader.Read());
            text = reader.GetString(0);
        }

        var expected = new List<string>();
        using (var reader = Execute("SELECT name FROM pragma_table_xinfo('t') ORDER BY cid"))
        {
            while (reader.Read())
            {
                var column = reader.GetString(0);
                Assert.Equal(raw.SQLITE_OK, raw.sqlite3_table_column_metadata(
                    connection.Handle, "main", "t", column, out _, out string collation, out _, out _, out var autoIncrement));
                expected.Add($"{column}: {collation} {autoIncrement != 0}");
            }
        }

        var facts = CreateTableParser.Parse(text);
        var actual = expected
            .Select(e => e[..e.LastIndexOf(':')])
            .Select(column => $"{column}: {facts.GetValueOrDefault(column).Collation ?? "BINARY"} {facts.GetValueOrDefault(column).AutoIncrement}");

        Assert.Equal(expected, actual);
        Assert.All(facts.Keys, name => Assert.Contains(expected, e => e.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)));

        SqliteDataReader Execute(string command)
        {
            var c = connection.CreateCommand();
            c.CommandText = command;
            return c.ExecuteReader();
        }
    }
}
