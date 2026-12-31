using System.Data;
using System.Data.Common;
using System.Globalization;

namespace EfTurso.Client;

/// <summary>
/// The collections of <see cref="TursoConnection.GetSchema(string, string[])"/>. Each one that describes the database is one
/// query, so one request to a server, whatever the number of tables.
/// </summary>
internal static class TursoSchema
{
    // What is not of the application: the tables of SQLite, of libSQL and of Turso Database, and the table that libSQL keeps
    // for each vector index, which only the name of the index gives away.
    private const string OfTheApplication =
        """
        m."name" NOT LIKE 'sqlite\_%' ESCAPE '\' AND m."name" NOT LIKE 'libsql\_%' ESCAPE '\' AND m."name" NOT LIKE '\_\_turso\_%' ESCAPE '\'
        AND NOT EXISTS (
            SELECT 1 FROM "sqlite_master" AS v
            WHERE v."type" = 'index' AND v."sql" LIKE '%libsql\_vector\_idx%' ESCAPE '\' AND m."name" = v."name" || '_shadow' COLLATE NOCASE)
        """;

    private static readonly Collection[] Collections =
    [
        new(DbMetaDataCollectionNames.MetaDataCollections, [], [], null, null),
        new(DbMetaDataCollectionNames.ReservedWords, [], [], null, null),
        new(
            "Tables",
            [new("TABLE_NAME", Kind.Text), new("TABLE_TYPE", Kind.Text)],
            ["m.\"name\"", "m.\"type\""],
            """
            SELECT m."name", m."type"
            FROM "sqlite_master" AS m
            WHERE m."type" IN ('table', 'view')
            """,
            "m.\"name\""),

        // "hidden" is 1 for the columns that a virtual table has for its own use, 2 and 3 for the generated ones.
        new(
            "Columns",
            [
                new("TABLE_NAME", Kind.Text), new("COLUMN_NAME", Kind.Text), new("ORDINAL_POSITION", Kind.Number),
                new("DATA_TYPE", Kind.Text), new("IS_NULLABLE", Kind.Flag), new("COLUMN_DEFAULT", Kind.Text),
                new("IS_PRIMARY_KEY", Kind.Flag), new("IS_GENERATED", Kind.Flag),
            ],
            ["m.\"name\"", "c.\"name\""],
            """
            SELECT m."name", c."name", c."cid" + 1, c."type", c."notnull" = 0, c."dflt_value", c."pk" > 0, c."hidden" > 1
            FROM "sqlite_master" AS m JOIN pragma_table_xinfo(m."name") AS c
            WHERE m."type" IN ('table', 'view') AND c."hidden" <> 1
            """,
            "m.\"name\", c.\"cid\""),
        new(
            "Indexes",
            [
                new("TABLE_NAME", Kind.Text), new("INDEX_NAME", Kind.Text), new("IS_UNIQUE", Kind.Flag),
                new("IS_PRIMARY_KEY", Kind.Flag), new("IS_PARTIAL", Kind.Flag),
            ],
            ["m.\"name\"", "i.\"name\""],
            """
            SELECT m."name", i."name", i."unique", i."origin" = 'pk', i."partial"
            FROM "sqlite_master" AS m JOIN pragma_index_list(m."name") AS i
            WHERE m."type" = 'table'
            """,
            "m.\"name\", i.\"name\""),

        // The names of the columns come from the table: Turso Database gives those of an index or of a key in lower case.
        new(
            "IndexColumns",
            [
                new("TABLE_NAME", Kind.Text), new("INDEX_NAME", Kind.Text), new("COLUMN_NAME", Kind.Text),
                new("ORDINAL_POSITION", Kind.Number), new("IS_DESCENDING", Kind.Flag),
            ],
            ["m.\"name\"", "i.\"name\"", "c.\"name\""],
            """
            SELECT m."name", i."name", c."name", x."seqno" + 1, x."desc"
            FROM "sqlite_master" AS m JOIN pragma_index_list(m."name") AS i JOIN pragma_index_xinfo(i."name") AS x
            LEFT JOIN pragma_table_xinfo(m."name") AS c ON c."cid" = x."cid"
            WHERE m."type" = 'table' AND x."key" = 1
            """,
            "m.\"name\", i.\"name\", x.\"seqno\""),

        // The engine does not say the name of a constraint, so there is one made of the table and the number of the key.
        // Without a column after REFERENCES, the key points to the primary key of the other table: "to" is NULL then, or empty.
        new(
            "ForeignKeys",
            [
                new("TABLE_NAME", Kind.Text), new("CONSTRAINT_NAME", Kind.Text), new("COLUMN_NAME", Kind.Text),
                new("ORDINAL_POSITION", Kind.Number), new("REFERENCED_TABLE_NAME", Kind.Text),
                new("REFERENCED_COLUMN_NAME", Kind.Text), new("UPDATE_RULE", Kind.Text), new("DELETE_RULE", Kind.Text),
            ],
            ["m.\"name\"", "'FK_' || m.\"name\" || '_' || f.\"id\""],
            """
            SELECT m."name", 'FK_' || m."name" || '_' || f."id", COALESCE(c."name", f."from"), f."seq" + 1, f."table",
                COALESCE(
                    (SELECT p."name" FROM pragma_table_xinfo(f."table") AS p
                     WHERE CASE WHEN COALESCE(f."to", '') = '' THEN p."pk" = f."seq" + 1 ELSE p."name" = f."to" COLLATE NOCASE END),
                    NULLIF(f."to", '')),
                f."on_update", f."on_delete"
            FROM "sqlite_master" AS m JOIN pragma_foreign_key_list(m."name") AS f
            LEFT JOIN pragma_table_xinfo(m."name") AS c ON c."name" = f."from" COLLATE NOCASE
            WHERE m."type" = 'table'
            """,
            "m.\"name\", f.\"id\", f.\"seq\""),
    ];

    // The list of sqlite3_keyword_name in SQLite 3.53.
    private const string ReservedWords =
        """
        ABORT ACTION ADD AFTER ALL ALTER ALWAYS ANALYZE AND AS ASC ATTACH AUTOINCREMENT BEFORE BEGIN BETWEEN BY CASCADE CASE CAST
        CHECK COLLATE COLUMN COMMIT CONFLICT CONSTRAINT CREATE CROSS CURRENT CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP DATABASE
        DEFAULT DEFERRABLE DEFERRED DELETE DESC DETACH DISTINCT DO DROP EACH ELSE END ESCAPE EXCEPT EXCLUDE EXCLUSIVE EXISTS
        EXPLAIN FAIL FILTER FIRST FOLLOWING FOR FOREIGN FROM FULL GENERATED GLOB GROUP GROUPS HAVING IF IGNORE IMMEDIATE IN INDEX
        INDEXED INITIALLY INNER INSERT INSTEAD INTERSECT INTO IS ISNULL JOIN KEY LAST LEFT LIKE LIMIT MATCH MATERIALIZED NATURAL
        NO NOT NOTHING NOTNULL NULL NULLS OF OFFSET ON OR ORDER OTHERS OUTER OVER PARTITION PLAN PRAGMA PRECEDING PRIMARY QUERY
        RAISE RANGE RECURSIVE REFERENCES REGEXP REINDEX RELEASE RENAME REPLACE RESTRICT RETURNING RIGHT ROLLBACK ROW ROWS
        SAVEPOINT SELECT SET TABLE TEMP TEMPORARY THEN TIES TO TRANSACTION TRIGGER UNBOUNDED UNION UNIQUE UPDATE USING VACUUM
        VALUES VIEW VIRTUAL WHEN WHERE WINDOW WITH WITHOUT
        """;

    private enum Kind
    {
        Text,
        Number,
        Flag,
    }

    private sealed record Column(string Name, Kind Kind);

    /// <param name="Name">The name, for which the case does not matter.</param>
    /// <param name="Columns">The columns of the result, in the order of the query.</param>
    /// <param name="Restrictions">The SQL expression each restriction is compared with.</param>
    /// <param name="Sql">The query up to its last condition; <see langword="null"/> when nothing is asked to the database.</param>
    /// <param name="Order">What follows <c>ORDER BY</c>.</param>
    private sealed record Collection(string Name, Column[] Columns, string[] Restrictions, string? Sql, string? Order);

    public static DataTable Get(TursoConnection connection, string collectionName, string?[]? restrictions)
    {
        var collection = Find(collectionName, restrictions);
        if (collection.Sql is null)
        {
            return Fixed(collection);
        }

        using var command = CreateCommand(connection, collection, restrictions);
        using var reader = command.ExecuteReader();
        var table = CreateTable(collection);
        while (reader.Read())
        {
            AddRow(table, collection, reader);
        }

        table.AcceptChanges();
        return table;
    }

    public static async Task<DataTable> GetAsync(
        TursoConnection connection, string collectionName, string?[]? restrictions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var collection = Find(collectionName, restrictions);
        if (collection.Sql is null)
        {
            return Fixed(collection);
        }

        var command = CreateCommand(connection, collection, restrictions);
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var table = CreateTable(collection);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    AddRow(table, collection, reader);
                }

                table.AcceptChanges();
                return table;
            }
        }
    }

    private static Collection Find(string collectionName, string?[]? restrictions)
    {
        ArgumentNullException.ThrowIfNull(collectionName);
        var collection = Array.Find(Collections, c => c.Name.Equals(collectionName, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException(
                $"The schema collection '{collectionName}' does not exist. The collections are: {string.Join(", ", Collections.Select(c => c.Name))}.",
                nameof(collectionName));
        if (restrictions?.Length > collection.Restrictions.Length)
        {
            throw new ArgumentException(
                $"The schema collection '{collection.Name}' has {collection.Restrictions.Length} restrictions, not {restrictions.Length}.",
                nameof(restrictions));
        }

        return collection;
    }

    private static TursoCommand CreateCommand(TursoConnection connection, Collection collection, string?[]? restrictions)
    {
        // In a pending transaction the query is part of it, so it sees the tables created there.
        var command = new TursoCommand(null, connection, connection.CurrentTransaction);
        var sql = $"{collection.Sql} AND {OfTheApplication}";
        for (var i = 0; i < restrictions?.Length; i++)
        {
            if (restrictions[i] is { } value)
            {
                // SQLite ignores the case of names.
                var name = string.Create(CultureInfo.InvariantCulture, $"@r{i}");
                sql += $" AND {collection.Restrictions[i]} = {name} COLLATE NOCASE";
                command.Parameters.AddWithValue(name, value);
            }
        }

        command.CommandText = $"{sql} ORDER BY {collection.Order}";
        return command;
    }

    private static DataTable CreateTable(Collection collection)
    {
        var table = new DataTable(collection.Name) { Locale = CultureInfo.InvariantCulture };
        foreach (var (name, kind) in collection.Columns)
        {
            _ = kind switch
            {
                Kind.Number => table.Columns.Add(name, typeof(int)),
                Kind.Flag => table.Columns.Add(name, typeof(bool)),
                _ => table.Columns.Add(name, typeof(string)),
            };
        }

        return table;
    }

    private static void AddRow(DataTable table, Collection collection, TursoDataReader reader)
    {
        var row = table.NewRow();
        for (var i = 0; i < collection.Columns.Length; i++)
        {
            row[i] = reader.IsDBNull(i) ? DBNull.Value : collection.Columns[i].Kind switch
            {
                Kind.Number => reader.GetInt32(i),
                Kind.Flag => reader.GetBoolean(i),
                _ => reader.GetString(i),
            };
        }

        table.Rows.Add(row);
    }

    private static DataTable Fixed(Collection collection)
    {
        var table = CreateTable(collection);
        if (collection.Name == DbMetaDataCollectionNames.ReservedWords)
        {
            table.Columns.Add(DbMetaDataColumnNames.ReservedWord, typeof(string));
            foreach (var word in ReservedWords.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                table.Rows.Add(word);
            }
        }
        else
        {
            table.Columns.Add(DbMetaDataColumnNames.CollectionName, typeof(string));
            table.Columns.Add(DbMetaDataColumnNames.NumberOfRestrictions, typeof(int));
            table.Columns.Add(DbMetaDataColumnNames.NumberOfIdentifierParts, typeof(int));
            foreach (var one in Collections)
            {
                // A name has one part: there is no schema or catalog before it.
                table.Rows.Add(one.Name, one.Restrictions.Length, one.Sql is null ? 0 : 1);
            }
        }

        table.AcceptChanges();
        return table;
    }
}
