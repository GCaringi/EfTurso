#pragma warning disable EF1001, EF1002
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;

namespace EfTurso.FunctionalTests;

/// <summary>
/// Migrations that rebuild a table with foreign keys (#6). SQLite cannot alter some things in place, so EF
/// copies the table: it turns <c>PRAGMA foreign_keys</c> off, rebuilds, and turns it on again. That only works
/// when every statement runs on the same session, and a failure in the middle must roll everything back.
/// </summary>
[Collection("Cloud")]
public class TursoTableRebuildMigrationTests
{
    private sealed class RbParent
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    private sealed class RbChild
    {
        public int Id { get; set; }
        public int ParentId { get; set; }
        public string Note { get; set; } = "";
    }

    // The model is what EF rebuilds the table from, so it describes the state after the migration.
    private sealed class MigrationContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseTurso(TursoTestTarget.ConnectionString);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RbParent>().ToTable("RbParent");
            modelBuilder.Entity<RbChild>(e =>
            {
                e.ToTable("RbChild");
                e.HasOne<RbParent>().WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Cascade);
            });
        }
    }

    private static void Run(MigrationContext context, params MigrationOperation[] operations)
    {
        var generator = context.GetService<IMigrationsSqlGenerator>();
        var executor = context.GetService<IMigrationCommandExecutor>();
        var connection = context.GetService<IRelationalConnection>();
        var commands = generator.Generate(operations, context.GetService<IDesignTimeModel>().Model);
        executor.ExecuteNonQuery(commands, connection);
    }

    private static void Sql(MigrationContext context, string sql) => context.Database.ExecuteSqlRaw(sql);

    private static long Scalar(MigrationContext context, string sql)
    {
        var connection = context.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened)
        {
            connection.Open();
        }

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        finally
        {
            if (opened)
            {
                connection.Close();
            }
        }
    }

    private static void Reset(MigrationContext context)
    {
        Sql(context, "DROP TABLE IF EXISTS \"RbChild\"");
        Sql(context, "DROP TABLE IF EXISTS \"RbParent\"");
    }

    private static void CreateTables(MigrationContext context)
    {
        Sql(context, "CREATE TABLE \"RbParent\" (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Name\" TEXT NOT NULL)");
        Sql(context, "CREATE TABLE \"RbChild\" (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"ParentId\" INTEGER NOT NULL, \"Note\" TEXT NULL, "
            + "FOREIGN KEY (\"ParentId\") REFERENCES \"RbParent\" (\"Id\") ON DELETE CASCADE)");
        Sql(context, "INSERT INTO \"RbParent\" VALUES (1, 'a'), (2, 'b')");
        Sql(context, "INSERT INTO \"RbChild\" VALUES (10, 1, 'x'), (11, 2, 'y')");
    }

    // Makes "Note" NOT NULL: SQLite cannot do that in place, so EF rebuilds the table.
    private static AlterColumnOperation MakeNoteRequired() => new()
    {
        Table = "RbChild",
        Name = "Note",
        ClrType = typeof(string),
        IsNullable = false,
        DefaultValue = "",
        OldColumn = new AddColumnOperation { Table = "RbChild", Name = "Note", ClrType = typeof(string), IsNullable = true },
    };

    [TursoFact]
    public void A_table_rebuild_keeps_the_rows_and_the_foreign_key()
    {
        using var context = new MigrationContext();
        Reset(context);
        try
        {
            CreateTables(context);

            Run(context, MakeNoteRequired());

            Assert.Equal(2, Scalar(context, "SELECT COUNT(*) FROM \"RbChild\""));
            Assert.Equal(1, Scalar(context, "SELECT COUNT(*) FROM pragma_foreign_key_list('RbChild')"));
            Assert.Equal(1, Scalar(context, "SELECT \"notnull\" FROM pragma_table_info('RbChild') WHERE name = 'Note'"));
        }
        finally
        {
            Reset(context);
        }
    }

    [TursoFact]
    public void A_table_rebuild_does_not_leave_foreign_keys_off_on_the_next_statement()
    {
        using var context = new MigrationContext();
        Reset(context);
        try
        {
            CreateTables(context);

            Run(context, MakeNoteRequired());

            // The cascade only runs with foreign keys on, on whichever session this statement lands.
            Sql(context, "DELETE FROM \"RbParent\" WHERE \"Id\" = 1");
            Assert.Equal(1, Scalar(context, "SELECT COUNT(*) FROM \"RbChild\""));
        }
        finally
        {
            Reset(context);
        }
    }

    [TursoFact]
    public void A_failing_rebuild_is_rolled_back_and_leaves_the_table_as_it_was()
    {
        using var context = new MigrationContext();
        Reset(context);
        try
        {
            CreateTables(context);
            Sql(context, "UPDATE \"RbChild\" SET \"Note\" = NULL WHERE \"Id\" = 11");

            // The copy into the NOT NULL column fails on the row with a null and no default is applied to it.
            var operation = MakeNoteRequired();
            operation.DefaultValue = null;
            Assert.ThrowsAny<Exception>(() => Run(context, operation));

            Assert.Equal(2, Scalar(context, "SELECT COUNT(*) FROM \"RbChild\""));
            Assert.Equal(0, Scalar(context, "SELECT \"notnull\" FROM pragma_table_info('RbChild') WHERE name = 'Note'"));
            Assert.Equal(0, Scalar(context, "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE '%RbChild%' AND name <> 'RbChild' COLLATE NOCASE AND substr(name, 1, 8) <> '__turso_'"));
        }
        finally
        {
            Reset(context);
        }
    }
}
