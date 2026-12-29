using System.Data;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary>
/// The <c>describe</c> request against a real server (#158). Tagged CloudSmoke: the point of SchemaOnly is that the
/// server does not run the statement.
/// </summary>
[Trait("Category", "CloudSmoke")]
public class CloudSchemaTests
{
    [TursoFact]
    public async Task SchemaOnly_describes_a_statement_without_running_it()
    {
        var table = "cloud_schema_" + Guid.NewGuid().ToString("N")[..8];
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        await Run($"CREATE TABLE {table} (id INTEGER PRIMARY KEY, name VARCHAR(20), price REAL)");
        try
        {
            await Run($"INSERT INTO {table} VALUES (1, 'a', 1.5)");

            await using (var select = new TursoCommand($"SELECT id, name, price, count(*) AS n FROM {table} WHERE id > @id", connection))
            await using (var reader = await select.ExecuteReaderAsync(CommandBehavior.SchemaOnly))
            {
                Assert.Equal(["id", "name", "price", "n"], Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));
                Assert.Equal(
                    [typeof(long), typeof(string), typeof(double), typeof(object)],
                    Enumerable.Range(0, reader.FieldCount).Select(reader.GetFieldType));
                Assert.Equal("VARCHAR(20)", reader.GetDataTypeName(1));
                Assert.False(await reader.ReadAsync());
            }

            await using (var delete = new TursoCommand($"DELETE FROM {table} RETURNING id", connection))
            await using (var reader = await delete.ExecuteReaderAsync(CommandBehavior.SchemaOnly))
            {
                Assert.Equal("id", reader.GetName(0));
            }

            // In a transaction it leaves the transaction open.
            await using (var transaction = (TursoTransaction)await connection.BeginTransactionAsync())
            {
                await using var insert = new TursoCommand($"INSERT INTO {table} VALUES (2, 'b', 2)", connection) { Transaction = transaction };
                await using (var reader = await insert.ExecuteReaderAsync(CommandBehavior.SchemaOnly))
                {
                    Assert.Equal(0, reader.FieldCount);
                }

                Assert.Equal(1, await insert.ExecuteNonQueryAsync());
                await transaction.RollbackAsync();
            }

            await using var count = new TursoCommand($"SELECT count(*) FROM {table}", connection);
            Assert.Equal(1L, await count.ExecuteScalarAsync());

            await using var wrong = new TursoCommand($"SELECT missing FROM {table}", connection);
            await Assert.ThrowsAsync<HranaException>(() => wrong.ExecuteReaderAsync(CommandBehavior.SchemaOnly));
        }
        finally
        {
            await Run($"DROP TABLE {table}");
        }

        async Task Run(string sql)
        {
            await using var command = new TursoCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
