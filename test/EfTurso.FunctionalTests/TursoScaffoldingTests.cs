#pragma warning disable EF1001 // the design-time services of the provider are internal API

using EfTurso.FunctionalTests.TestUtilities;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.Extensions.DependencyInjection;

namespace EfTurso.FunctionalTests;

/// <summary>What <c>dotnet ef dbcontext scaffold</c> generates from an existing database (#152).</summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoScaffoldingTests
{
#if TURSO_DATABASE
    private const string UseMethod = "UseTursoDatabase";
#else
    private const string UseMethod = "UseTurso";
#endif

    // One script, so that it is one request.
    private const string Schema = """
        CREATE TABLE authors (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL COLLATE NOCASE, email TEXT UNIQUE);
        CREATE TABLE books (
            id INTEGER PRIMARY KEY,
            author_id INTEGER NOT NULL REFERENCES authors (id) ON DELETE CASCADE,
            title TEXT NOT NULL DEFAULT 'untitled',
            price REAL,
            cover BLOB,
            published TEXT);
        CREATE INDEX ix_books_title ON books (title DESC);
        CREATE VIEW book_titles AS SELECT id, title FROM books;
        CREATE TABLE "__EFMigrationsLock" (Id INTEGER PRIMARY KEY, Timestamp TEXT NOT NULL);
        CREATE TABLE "__EFMigrationsHistory" (MigrationId TEXT NOT NULL PRIMARY KEY, ProductVersion TEXT NOT NULL);
        INSERT INTO authors (name) VALUES ('Ada');
        INSERT INTO books (author_id, published) VALUES (1, '1843-09-01 10:30:00');
        """;

    private static async Task RunAsync(string schema, Action<IReverseEngineerScaffolder> test)
    {
        await TursoTestStore.DropAllTablesAsync(TursoTestTarget.ConnectionString);
        try
        {
            await using (var connection = TestConnection.Create())
            {
                await connection.OpenAsync();
                await using var command = new TursoCommand(schema, connection);
                await command.ExecuteNonQueryAsync();
            }

            var services = new ServiceCollection().AddEntityFrameworkDesignTimeServices();
            new TursoDesignTimeServices().ConfigureDesignTimeServices(services);
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            test(scope.ServiceProvider.GetRequiredService<IReverseEngineerScaffolder>());
        }
        finally
        {
            await TursoTestStore.DropAllTablesAsync(TursoTestTarget.ConnectionString);
        }
    }

    private static ScaffoldedModel Scaffold(IReverseEngineerScaffolder scaffolder, params string[] tables)
        => scaffolder.ScaffoldModel(
            TursoTestTarget.ConnectionString,
            new DatabaseModelFactoryOptions(tables),
            new ModelReverseEngineerOptions(),
            new ModelCodeGenerationOptions
            {
                ModelNamespace = "Scaffolded",
                ContextName = "ShopContext",
                ConnectionString = "Server=https://example.turso.io",
                UseNullableReferenceTypes = true,
                Language = "C#",
            });

    private static string Block(string code, string from)
    {
        var start = code.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{from}' not found in:\n{code}");
        return code[start..(code.IndexOf(';', start) + 1)];
    }

    [TursoFact]
    public Task The_model_has_what_the_database_has()
        => RunAsync(Schema, scaffolder =>
        {
            var model = Scaffold(scaffolder);
            var context = model.ContextFile.Code;

            // The tables of the migrations are not tables of the application.
            Assert.Equal(["Author.cs", "Book.cs", "BookTitle.cs"], model.AdditionalFiles.Select(f => f.Path).Order());
            Assert.Contains($"optionsBuilder.{UseMethod}(\"Server=https://example.turso.io\")", context, StringComparison.Ordinal);
            Assert.DoesNotContain("UseSqlite", context, StringComparison.Ordinal);

            // AUTOINCREMENT: the key is generated, which is the convention, so nothing is written for it. The other key is
            // written as in the Sqlite provider.
            Assert.DoesNotContain("ValueGeneratedNever", context[..context.IndexOf("Entity<Book>", StringComparison.Ordinal)], StringComparison.Ordinal);
            Assert.Contains("ValueGeneratedNever", context, StringComparison.Ordinal);
            Assert.Contains(".UseCollation(\"NOCASE\")", Block(context, "entity.Property(e => e.Name)"), StringComparison.Ordinal);

            Assert.Contains("\"IX_authors_email\").IsUnique()", context, StringComparison.Ordinal);
            Assert.Contains("\"ix_books_title\").IsDescending()", context, StringComparison.Ordinal);
            Assert.Contains(".HasDefaultValue(\"untitled\")", context, StringComparison.Ordinal);
            Assert.Contains(".ToView(\"book_titles\")", context, StringComparison.Ordinal);
            Assert.Contains("WithMany(p => p.Books).HasForeignKey(d => d.AuthorId)", context, StringComparison.Ordinal);

            // Types come from the declared type, and for TEXT from the values.
            var book = model.AdditionalFiles.Single(f => f.Path == "Book.cs").Code;
            Assert.Contains("public int AuthorId", book, StringComparison.Ordinal);
            Assert.Contains("public double? Price", book, StringComparison.Ordinal);
            Assert.Contains("public byte[]? Cover", book, StringComparison.Ordinal);
            Assert.Contains("public DateTime? Published", book, StringComparison.Ordinal);
        });

    [TursoFact]
    public Task An_index_on_an_expression_is_refused_with_its_name()
        => RunAsync(
            "CREATE TABLE plain (id INTEGER PRIMARY KEY); CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT); CREATE INDEX ix_lower ON people (lower(name));",
            scaffolder =>
            {
                var ex = Assert.Throws<NotSupportedException>(() => Scaffold(scaffolder));
                Assert.Contains("'ix_lower' of the table 'people'", ex.Message, StringComparison.Ordinal);

                Assert.Equal("Plain.cs", Assert.Single(Scaffold(scaffolder, "plain").AdditionalFiles).Path);
            });
}
