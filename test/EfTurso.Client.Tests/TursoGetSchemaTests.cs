using System.Data;
using System.Data.Common;
using EfTurso.TestInfrastructure;

namespace EfTurso.Client.Tests;

/// <summary><c>DbConnection.GetSchema</c> (#277).</summary>
public class TursoGetSchemaTests
{
    private sealed class CountingHandler() : DelegatingHandler(new SocketsHttpHandler())
    {
        public int Requests { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return base.Send(request, cancellationToken);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task The_collections_and_the_reserved_words_need_no_open_connection()
    {
        using var connection = new TursoConnection();

        var collections = connection.GetSchema();
        Assert.Equal(DbMetaDataCollectionNames.MetaDataCollections, collections.TableName);
        Assert.Equal(
            [
                ("MetaDataCollections", 0), ("ReservedWords", 0), ("Tables", 2), ("Columns", 2), ("Indexes", 2), ("IndexColumns", 3),
                ("ForeignKeys", 2),
            ],
            collections.Rows.Cast<DataRow>().Select(r => (
                (string)r[DbMetaDataColumnNames.CollectionName], (int)r[DbMetaDataColumnNames.NumberOfRestrictions])));
        Assert.Equal(collections.Rows.Count, (await connection.GetSchemaAsync()).Rows.Count);
        Assert.Equal(collections.Rows.Count, connection.GetSchema("metadatacollections").Rows.Count);

        var words = connection.GetSchema("ReservedWords").Rows.Cast<DataRow>().Select(r => (string)r[DbMetaDataColumnNames.ReservedWord]).ToList();
        Assert.Equal(147, words.Distinct().Count());
        Assert.Equal(147, words.Count);
        Assert.Contains("SELECT", words);
        Assert.Equal(words.Count, (await connection.GetSchemaAsync("ReservedWords")).Rows.Count);
    }

    [Fact]
    public async Task Wrong_arguments_and_a_closed_connection_are_refused()
    {
        using var connection = new TursoConnection("Server=http://localhost:9");

        var missing = Assert.Throws<ArgumentException>(() => connection.GetSchema("Procedures"));
        Assert.Contains("'Procedures'", missing.Message, StringComparison.Ordinal);
        Assert.Contains("ForeignKeys", missing.Message, StringComparison.Ordinal);
        Assert.Contains("'Procedures'", (await Assert.ThrowsAsync<ArgumentException>(() => connection.GetSchemaAsync("Procedures"))).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => connection.GetSchema(null!));
        Assert.Contains(
            "has 2 restrictions, not 3", Assert.Throws<ArgumentException>(() => connection.GetSchema("Tables", ["a", "table", "b"])).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => connection.GetSchema("ReservedWords", ["a"]));

        Assert.Throws<InvalidOperationException>(() => connection.GetSchema("Tables"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => connection.GetSchemaAsync("Tables"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.GetSchemaAsync("Tables", new CancellationToken(true)));
    }

    [TursoFact]
    public async Task A_server_describes_its_tables()
    {
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        await SchemaChecks.RunAsync(connection);
    }

    [TursoFact]
    public async Task Each_collection_is_one_request()
    {
        using var handler = new CountingHandler();
        using var client = new HttpClient(handler);
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString, client);
        await connection.OpenAsync();
        foreach (var name in new[] { "Tables", "Columns", "Indexes", "IndexColumns", "ForeignKeys" })
        {
            var before = handler.Requests;
            connection.GetSchema(name);
            Assert.Equal(before + 1, handler.Requests);
            await connection.GetSchemaAsync(name);
            Assert.Equal(before + 2, handler.Requests);
        }
    }

    [TursoFact]
    public async Task The_table_that_libSQL_keeps_for_a_vector_index_is_left_out()
    {
        var table = $"Vectors_{Guid.NewGuid():N}";
        await using var connection = new TursoConnection(TursoTestTarget.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await RunAsync($"CREATE TABLE {table} (Id INTEGER PRIMARY KEY, V F32_BLOB(3))");
        await RunAsync($"CREATE TABLE {table}_shadow (Id INTEGER PRIMARY KEY)"); // of the application: no index has this name
        try
        {
            await RunAsync($"CREATE INDEX {table}_v ON {table} (libsql_vector_idx(V))");
        }
        catch (HranaException ex) when (ex.Message.Contains("no such function", StringComparison.Ordinal))
        {
            return; // Turso Database has no such index
        }

        Assert.Equal(1L, await RunAsync($"SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}_v_shadow'"));
        Assert.Equal(
            [table, $"{table}_shadow"],
            connection.GetSchema("Tables").Rows.Cast<DataRow>().Select(r => (string)r["TABLE_NAME"]).Where(n => n.StartsWith(table, StringComparison.Ordinal)));
        Assert.Empty(connection.GetSchema("Columns", [$"{table}_v_shadow"]).Rows);

        async Task<object?> RunAsync(string sql)
        {
            await using var command = new TursoCommand(sql, connection, transaction);
            return await command.ExecuteScalarAsync();
        }
    }
}
