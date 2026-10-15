using System.Data.Common;
using Xunit;

namespace EfTurso.Data.Tests;

/// <summary>
/// Runs a [Fact] only when Turso Cloud credentials are available in the environment.
/// </summary>
public sealed class CloudFactAttribute : FactAttribute
{
    public CloudFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_URL"))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TURSO_TOKEN")))
        {
            Skip = "Set TURSO_URL and TURSO_TOKEN to run Turso Cloud integration tests.";
        }
    }
}

/// <summary>
/// Fase 2 DoD: CRUD + transactions verified against a real Turso Cloud database.
/// These tests write to the cloud DB (unique table per run) and clean up after themselves.
/// </summary>
public class CloudCrudTests
{
    private static string ConnectionString
        => $"Server={Environment.GetEnvironmentVariable("TURSO_URL")};Token={Environment.GetEnvironmentVariable("TURSO_TOKEN")}";

    private static string UniqueTableName => "cloud_ef_test_" + Guid.NewGuid().ToString("N")[..8];

    [CloudFact]
    public void Crud_RoundTrip_AgainstCloud()
    {
        var table = UniqueTableName;
        using var connection = new TursoConnection(ConnectionString);
        connection.Open();
        try
        {
            using (var create = connection.CreateCommand())
            {
                create.CommandText = $"CREATE TABLE {table} (id INTEGER PRIMARY KEY, name TEXT NOT NULL, score REAL)";
                create.ExecuteNonQuery();
            }

            using (var insert = connection.CreateCommand())
            {
                insert.CommandText = $"INSERT INTO {table} (id, name, score) VALUES (:id, :name, :score)";
                var id = insert.CreateParameter();
                id.ParameterName = ":id";
                id.Value = 42L;
                insert.Parameters.Add(id);
                var name = insert.CreateParameter();
                name.ParameterName = ":name";
                name.Value = "Cloudy";
                insert.Parameters.Add(name);
                var score = insert.CreateParameter();
                score.ParameterName = ":score";
                score.Value = 9.5;
                insert.Parameters.Add(score);
                Assert.Equal(1, insert.ExecuteNonQuery());
            }

            using (var select = connection.CreateCommand())
            {
                select.CommandText = $"SELECT id, name, score FROM {table} WHERE id = :id";
                var id = select.CreateParameter();
                id.ParameterName = ":id";
                id.Value = 42L;
                select.Parameters.Add(id);
                using var reader = select.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal(42L, reader.GetInt64(0));
                Assert.Equal("Cloudy", reader.GetString(1));
                Assert.Equal(9.5, reader.GetDouble(2));
                Assert.False(reader.Read());
            }

            using (var delete = connection.CreateCommand())
            {
                delete.CommandText = $"DELETE FROM {table} WHERE id = :id";
                var id = delete.CreateParameter();
                id.ParameterName = ":id";
                id.Value = 42L;
                delete.Parameters.Add(id);
                Assert.Equal(1, delete.ExecuteNonQuery());
            }

            using (var count = connection.CreateCommand())
            {
                count.CommandText = $"SELECT COUNT(*) FROM {table}";
                Assert.Equal(0L, count.ExecuteScalar());
            }
        }
        finally
        {
            DropTable(connection, table);
        }
    }

    [CloudFact]
    public void Transaction_Commit_Persists_AgainstCloud()
    {
        var table = UniqueTableName;
        using var connection = new TursoConnection(ConnectionString);
        connection.Open();
        try
        {
            using (var create = connection.CreateCommand())
            {
                create.CommandText = $"CREATE TABLE {table} (id INTEGER PRIMARY KEY, v TEXT)";
                create.ExecuteNonQuery();
            }

            using (var transaction = connection.BeginTransaction())
            {
                using var insert = connection.CreateCommand();
                insert.CommandText = $"INSERT INTO {table} (id, v) VALUES (:id, :v)";
                var id = insert.CreateParameter();
                id.ParameterName = ":id";
                id.Value = 1L;
                insert.Parameters.Add(id);
                var value = insert.CreateParameter();
                value.ParameterName = ":v";
                value.Value = "committed";
                insert.Parameters.Add(value);
                insert.ExecuteNonQuery();
                transaction.Commit();
            }

            using var select = connection.CreateCommand();
            select.CommandText = $"SELECT v FROM {table} WHERE id = 1";
            Assert.Equal("committed", select.ExecuteScalar());
        }
        finally
        {
            DropTable(connection, table);
        }
    }

    [CloudFact]
    public void Transaction_Rollback_Undoes_AgainstCloud()
    {
        var table = UniqueTableName;
        using var connection = new TursoConnection(ConnectionString);
        connection.Open();
        try
        {
            using (var create = connection.CreateCommand())
            {
                create.CommandText = $"CREATE TABLE {table} (id INTEGER PRIMARY KEY, v TEXT)";
                create.ExecuteNonQuery();
            }

            using (var transaction = connection.BeginTransaction())
            {
                using var insert = connection.CreateCommand();
                insert.CommandText = $"INSERT INTO {table} (id, v) VALUES (:id, :v)";
                var id = insert.CreateParameter();
                id.ParameterName = ":id";
                id.Value = 2L;
                insert.Parameters.Add(id);
                var value = insert.CreateParameter();
                value.ParameterName = ":v";
                value.Value = "rolled-back";
                insert.Parameters.Add(value);
                insert.ExecuteNonQuery();
                transaction.Rollback();
            }

            using var select = connection.CreateCommand();
            select.CommandText = $"SELECT COUNT(*) FROM {table} WHERE id = 2";
            Assert.Equal(0L, select.ExecuteScalar());
        }
        finally
        {
            DropTable(connection, table);
        }
    }

    private static void DropTable(DbConnection connection, string table)
    {
        using var drop = connection.CreateCommand();
        drop.CommandText = $"DROP TABLE IF EXISTS {table}";
        drop.ExecuteNonQuery();
    }
}
