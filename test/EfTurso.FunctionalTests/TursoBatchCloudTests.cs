using EfTurso.Client;
using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.TestInfrastructure;

namespace EfTurso.FunctionalTests;

/// <summary>
/// <see cref="TursoBatch" /> sends its statements as one Hrana <c>batch</c> request with a condition on each step
/// (#113). Tagged CloudSmoke so the release gate proves that Turso Cloud runs the conditions like <c>sqld</c> does:
/// it stops at the first failed statement and reports its code.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoBatchCloudTests
{
    private static void Run(TursoConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static TursoBatchCommand Insert(string table, long id)
    {
        var command = new TursoBatchCommand($"INSERT INTO {table} (id) VALUES (:id)");
        command.Parameters.Add(new TursoParameter { ParameterName = ":id", Value = id });
        return command;
    }

    [TursoFact]
    public void A_batch_runs_in_one_request_and_stops_at_the_first_failed_statement()
    {
        var table = "batch_cloud_" + Guid.NewGuid().ToString("N")[..8];
        using var connection = TestConnection.Create();
        connection.Open();
        Run(connection, $"CREATE TABLE {table} (id INTEGER PRIMARY KEY)");
        try
        {
            using (var ok = connection.CreateBatch())
            {
                ok.BatchCommands.Add(Insert(table, 1));
                ok.BatchCommands.Add(Insert(table, 2));
                Assert.Equal(2, ok.ExecuteNonQuery());
            }

            using var failing = connection.CreateBatch();
            failing.BatchCommands.Add(Insert(table, 3));
            failing.BatchCommands.Add(Insert(table, 1)); // primary key violation
            failing.BatchCommands.Add(Insert(table, 4));

            var ex = Assert.ThrowsAny<TursoException>(() => failing.ExecuteNonQuery());
            Assert.Equal("SQLITE_CONSTRAINT", ex.SqliteCode);
            Assert.Contains("statement 1", ex.Message, StringComparison.Ordinal);

            using var count = connection.CreateCommand();
            count.CommandText = $"SELECT group_concat(id) FROM (SELECT id FROM {table} ORDER BY id)";
            Assert.Equal("1,2,3", count.ExecuteScalar()); // 3 ran, 4 was skipped
        }
        finally
        {
            Run(connection, $"DROP TABLE IF EXISTS {table}");
        }
    }
}
