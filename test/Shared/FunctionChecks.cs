using System.Runtime.CompilerServices;
using EfTurso.Client;
using Xunit;

namespace EfTurso.TestInfrastructure;

/// <summary>Functions, aggregates and collations written in C# (#279). The same checks run on a file of each engine.</summary>
internal static class FunctionChecks
{
    private enum Level
    {
        Low = 1,
        High = 3,
    }

    /// <param name="connection">A connection to an empty file. It is closed and opened.</param>
    /// <param name="errorEndsTransaction">For Turso Database: the error of a function rolls the whole transaction back.</param>
    public static void Run(TursoConnection connection, bool errorEndsTransaction = false)
    {
        connection.Close();
        connection.CreateFunction("initials", (string name) => string.Concat(name.Split(' ').Select(w => w[0]))); // before it is open
        connection.Open();
        Assert.Equal("AL", Scalar(connection, "SELECT initials('Ada Lovelace')"));
        Execute(connection, "CREATE TABLE People (Name TEXT, Team TEXT, Points INTEGER)");
        Execute(connection, "INSERT INTO People VALUES ('n10', 'a', 1), ('n9', 'a', 2), ('N1', 'b', 5), (NULL, 'c', NULL)");

        Values(connection);
        Aggregates(connection);
        Collations(connection);
        Errors(connection, errorEndsTransaction);

        // The native connection forgets them; ours does not.
        connection.CreateFunction("twice", (long x) => 2 * x);
        connection.CreateAggregate("points", 0L, (long total, long? x) => total + (x ?? 0));
        connection.CreateCollation("NUMERIC_ORDER", Natural);
        connection.Close();
        connection.Open();
        Assert.Equal(6L, Scalar(connection, "SELECT TWICE(3)"));
        Assert.Equal(8L, Scalar(connection, "SELECT points(Points) FROM People"));
        Assert.Equal("N1,n9,n10", Names(connection));

        // The last one replaces the one before, and null removes it, also for the next time.
        connection.CreateFunction("Twice", (long x) => x + x + 1);
        Assert.Equal(7L, Scalar(connection, "SELECT twice(3)"));
        connection.CreateFunction("twice", (Func<long, long>?)null);
        connection.CreateFunction("twice", (Func<long, long>?)null); // nothing to remove
        connection.CreateAggregate("points", 0L, (Func<long, long?, long>?)null);
        connection.CreateCollation("numeric_order", null);
        for (var i = 0; i < 2; i++)
        {
            Assert.Throws<TursoException>(() => Scalar(connection, "SELECT twice(3)"));
            Assert.Throws<TursoException>(() => Scalar(connection, "SELECT points(Points) FROM People"));
            Assert.Throws<TursoException>(() => Names(connection));
            connection.Close();
            connection.Open();
        }
    }

    private static void Values(TursoConnection connection)
    {
        var id = Guid.NewGuid();
        var day = new DateTime(2026, 12, 31, 10, 30, 0);
        connection.CreateFunction("same_guid", (Guid x) => x);
        connection.CreateFunction("next_day", (DateTime x) => x.AddDays(1));
        connection.CreateFunction("half", (decimal x) => x / 2);
        connection.CreateFunction("upgrade", (Level x) => x == Level.Low ? Level.High : x);
        connection.CreateFunction("backwards", (byte[] x) => x.Reverse().ToArray());
        connection.CreateFunction("negate", (double x) => -x);
        connection.CreateFunction("is_null", (string? x) => x is null);
        connection.CreateFunction("or_zero", (int? x) => x ?? 0);
        connection.CreateFunction("no_value", () => (string?)null);
        connection.CreateFunction("types", (object?[] x) => string.Join(",", x.Select(v => v?.GetType().Name ?? "null")));
        connection.CreateFunction(
            "join8", (string a, string b, string c, string d, string e, string f, string g, long h) => a + b + c + d + e + f + g + h, isDeterministic: true);

        Assert.Equal(id.ToString().ToUpperInvariant(), Scalar(connection, "SELECT same_guid(@v)", id));
        Assert.Equal("2027-01-01 10:30:00", Scalar(connection, "SELECT next_day(@v)", day));
        Assert.Equal("0.1000000000000000000000000001", Scalar(connection, "SELECT half(@v)", 0.2000000000000000000000000002m));
        Assert.Equal(3L, Scalar(connection, "SELECT upgrade(1)"));
        Assert.Equal("030201", Convert.ToHexString((byte[])Scalar(connection, "SELECT backwards(x'010203')")!));
        Assert.Empty((byte[])Scalar(connection, "SELECT backwards(x'')")!);
        Assert.Equal(-1.5, Scalar(connection, "SELECT negate(1.5)"));
        Assert.Equal("1,0", Scalar(connection, "SELECT is_null(NULL) || ',' || is_null('')"));
        Assert.Equal(0L, Scalar(connection, "SELECT or_zero(NULL)"));
        Assert.Equal(DBNull.Value, Scalar(connection, "SELECT no_value()"));
        Assert.Equal("Int64,Double,String,Byte[],null", Scalar(connection, "SELECT types(1, 1.5, 'è😀', x'00', NULL)"));
        Assert.Equal(string.Empty, Scalar(connection, "SELECT types()"));
        Assert.Equal("è😀bcdefg8", Scalar(connection, "SELECT join8('è😀', 'b', 'c', 'd', 'e', 'f', 'g', 8)"));
        Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM People WHERE is_null(Name)"));
    }

    private static void Aggregates(TursoConnection connection)
    {
        connection.CreateAggregate("longest", string.Empty, (string longest, string? x) => x?.Length > longest.Length ? x : longest);
        connection.CreateAggregate("average", (Sum: 0m, Count: 0), ((decimal Sum, int Count) acc, long? x) => x is { } v ? (acc.Sum + v, acc.Count + 1) : acc,
            acc => acc.Count == 0 ? (decimal?)null : acc.Sum / acc.Count);
        connection.CreateAggregate("row_count", 0, (int count) => count + 1);
        connection.CreateAggregate("all_values", 0, (int count, object?[] row) => count + row.Length);
        connection.CreateAggregate("weighted", 0L, (long total, long? x, long y) => total + ((x ?? 0) * y));

        Assert.Equal("n10", Scalar(connection, "SELECT longest(Name) FROM People"));
        Assert.Equal("a:1.5,b:5.0,c:", Scalar(connection,
            "SELECT group_concat(Team || ':' || ifnull(V, ''), ',') FROM (SELECT Team, average(Points) AS V FROM People GROUP BY Team ORDER BY Team)"));
        Assert.Equal(4L, Scalar(connection, "SELECT row_count() FROM People"));
        Assert.Equal(8L, Scalar(connection, "SELECT all_values(Name, Team) FROM People"));
        Assert.Equal(24L, Scalar(connection, "SELECT weighted(Points, 3) FROM People"));
        Assert.Equal("0|0", Scalar(connection, "SELECT row_count() || '|' || weighted(Points, 1) FROM People WHERE Team = 'none'"));
    }

    private static void Collations(TursoConnection connection)
    {
        connection.CreateCollation("NUMERIC_ORDER", Natural);
        Assert.Equal("N1,n9,n10", Names(connection));
        Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM People WHERE Name = 'N9' COLLATE numeric_order"));
        Assert.Equal("n10", Scalar(connection, "SELECT MAX(Name COLLATE NUMERIC_ORDER) FROM People"));
    }

    private static void Errors(TursoConnection connection, bool errorEndsTransaction)
    {
        connection.CreateFunction("fail_row", (long x) => x == 5 ? throw new InvalidDataException("no fives") : x);
        connection.CreateAggregate("fail_step", 0L, (long _, long x) => x == 5 ? throw new InvalidDataException("no fives") : x);
        connection.CreateAggregate("fail_end", 0L, (long total, long? _) => total, new Func<long, long>(_ => throw new InvalidDataException("no fives")));
        connection.CreateCollation("BROKEN", (_, _) => throw new InvalidDataException("no fives"));

        foreach (var sql in new[]
        {
            "SELECT fail_row(5)", "UPDATE People SET Points = fail_row(Points)", "SELECT fail_step(Points) FROM People WHERE Points > 0",
            "SELECT fail_end(Points) FROM People", "SELECT fail_end(Points) FROM People WHERE 0", "SELECT Name FROM People ORDER BY Name COLLATE BROKEN",
            "DELETE FROM People WHERE Name = 'x' COLLATE BROKEN", "INSERT INTO People SELECT Name, 'new', 0 FROM People ORDER BY Name COLLATE BROKEN",
        })
        {
            var error = Assert.Throws<TursoException>(() => Execute(connection, sql));
            Assert.Contains("no fives", error.Message, StringComparison.Ordinal);
            Assert.Equal("SQLITE_ERROR", error.SqliteCode);
            Assert.IsType<InvalidDataException>(error.InnerException);
            Assert.False(error.IsTransient);
            Assert.Equal("4|8", Scalar(connection, "SELECT COUNT(*) || '|' || SUM(Points) FROM People")); // nothing was saved
        }

        // A script stops there too.
        Assert.IsType<InvalidDataException>(Assert.Throws<TursoException>(
            () => Execute(connection, "UPDATE People SET Points = 0 WHERE Name = 'x'; DELETE FROM People WHERE Name = 'x' COLLATE BROKEN; DELETE FROM People")).InnerException);
        Assert.Equal(4L, Scalar(connection, "SELECT COUNT(*) FROM People"));

        using (var transaction = connection.BeginTransaction())
        {
            Execute(connection, "INSERT INTO People VALUES ('new', 'd', 1)", transaction);
            Assert.Throws<TursoException>(() => Execute(connection, "SELECT fail_row(5)", transaction));
            if (errorEndsTransaction)
            {
                Assert.Throws<InvalidOperationException>(() => Scalar(connection, "SELECT 1", null, transaction));
            }
            else
            {
                Assert.Equal(5L, Scalar(connection, "SELECT COUNT(*) FROM People", null, transaction));
            }

            transaction.Rollback();
        }

        // A failed collation ends the transaction with both engines.
        using (var transaction = connection.BeginTransaction())
        {
            Execute(connection, "INSERT INTO People VALUES ('new', 'd', 1)", transaction);
            Assert.Throws<TursoException>(() => Execute(connection, "DELETE FROM People WHERE Name = 'x' COLLATE BROKEN", transaction));
            Assert.Throws<InvalidOperationException>(() => Scalar(connection, "SELECT 1", null, transaction));
            transaction.Rollback();
        }

        Assert.Equal(4L, Scalar(connection, "SELECT COUNT(*) FROM People"));

        // NULL needs a type for it, and a number of arguments that is wrong is an error.
        connection.CreateFunction("plus", (long x) => x + 1);
        Assert.IsType<InvalidCastException>(Assert.Throws<TursoException>(() => Scalar(connection, "SELECT plus(NULL)")).InnerException);
        Assert.Throws<TursoException>(() => Scalar(connection, "SELECT plus(1, 2)"));
        connection.CreateFunction("strange", () => new object());
        Assert.IsType<NotSupportedException>(Assert.Throws<TursoException>(() => Scalar(connection, "SELECT strange()")).InnerException);

        // The connection that is calling the function cannot be used or closed by it.
        connection.CreateFunction("again", () => Scalar(connection, "SELECT 1"));
        connection.CreateFunction("close", () =>
        {
            connection.Close();
            return 1;
        });
        connection.CreateFunction("create_other", () =>
        {
            connection.CreateFunction("other", () => 1);
            return 1;
        });
        foreach (var name in new[] { "again", "close", "create_other" })
        {
            Assert.IsType<InvalidOperationException>(Assert.Throws<TursoException>(() => Scalar(connection, $"SELECT {name}()")).InnerException);
        }

        Assert.Equal(1L, Scalar(connection, "SELECT 1"));
        Assert.Throws<ArgumentException>(() => connection.CreateFunction(string.Empty, () => 1));
        Assert.Throws<ArgumentException>(() => connection.CreateCollation("a\0b", Natural));
    }

    /// <summary>The native library has only a handle to a function, so the garbage collector must not take it away, and must take away a connection nobody closed.</summary>
    /// <param name="open">Opens a connection.</param>
    public static void Memory(Func<TursoConnection> open)
    {
        using (var connection = open())
        {
            Register(connection);
            for (var i = 0; i < 20; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Assert.Equal(43L, Scalar(connection, "SELECT captured(1)"));
            }
        }

        var forgotten = Forget(open);
        for (var i = 0; i < 20 && forgotten.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(forgotten.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Register(TursoConnection connection)
        {
            var captured = new List<long> { 42 };
            connection.CreateFunction("captured", (long x) => x + captured[0]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Forget(Func<TursoConnection> open)
        {
            var connection = open();
            Register(connection);
            Assert.Equal(43L, Scalar(connection, "SELECT captured(1)"));
            return new WeakReference(connection);
        }
    }

    // Numbers inside a text in the order of their value, without case.
    private static int Natural(string left, string right)
        => string.Compare(left, right, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.CompareOptions.NumericOrdering | System.Globalization.CompareOptions.IgnoreCase);

    private static object? Names(TursoConnection connection)
        => Scalar(connection, "SELECT group_concat(Name) FROM (SELECT Name FROM People WHERE Name IS NOT NULL ORDER BY Name COLLATE NUMERIC_ORDER)");

    private static void Execute(TursoConnection connection, string sql, TursoTransaction? transaction = null)
    {
        using var command = new TursoCommand(sql, connection, transaction);
        command.ExecuteNonQuery();
    }

    private static object? Scalar(TursoConnection connection, string sql, object? value = null, TursoTransaction? transaction = null)
    {
        using var command = new TursoCommand(sql, connection, transaction);
        if (value is not null)
        {
            command.Parameters.Add(new TursoParameter("@v", value));
        }

        return command.ExecuteScalar();
    }
}
