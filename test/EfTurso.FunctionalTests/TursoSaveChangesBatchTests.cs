using EfTurso.Client;
using EfTurso.TestInfrastructure;
using Microsoft.EntityFrameworkCore;

namespace EfTurso.FunctionalTests;

/// <summary>
/// <c>SaveChanges</c> with several rows in one request (#143), on a real server: what is stored, the generated keys and
/// what is left after a failure. The requests themselves are checked by the unit tests, on a fake server.
/// </summary>
[Collection("Cloud")]
[Trait("Category", "CloudSmoke")]
public class TursoSaveChangesBatchTests
{
    private sealed class Author
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public List<Book> Books { get; } = [];
    }

    private sealed class Book
    {
        public long Id { get; set; }
        public long AuthorId { get; set; }
        public string Title { get; set; } = "";
        public int Version { get; set; }
    }

    private sealed class Note
    {
        public long Id { get; set; }
        public string Text { get; set; } = "";
    }

    private sealed class LibraryContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Author> Authors => Set<Author>();
        public DbSet<Book> Books => Set<Book>();
        public DbSet<Note> Notes => Set<Note>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Author>().ToTable("batch_authors");
            modelBuilder.Entity<Book>(b =>
            {
                b.ToTable("batch_books");
                b.Property(x => x.Version).IsConcurrencyToken();
            });
            // EF writes INSERT; SELECT for this table: two statements for one row.
            modelBuilder.Entity<Note>().ToTable("batch_notes", t => t.UseSqlReturningClause(false));
        }
    }

    private static LibraryContext CreateContext()
        => new(new DbContextOptionsBuilder().UseTurso(TursoTestTarget.ConnectionString).Options);

    private static async Task RunAsync(Func<Task> test)
    {
        await using var setup = CreateContext();

        async Task DropAsync()
        {
            await setup.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS batch_books");
            await setup.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS batch_authors");
            await setup.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS batch_notes");
        }

        await DropAsync();
        try
        {
            await setup.Database.ExecuteSqlRawAsync("CREATE TABLE batch_authors (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL UNIQUE)");
            await setup.Database.ExecuteSqlRawAsync(
                "CREATE TABLE batch_books (Id INTEGER PRIMARY KEY, AuthorId INTEGER NOT NULL REFERENCES batch_authors (Id), Title TEXT NOT NULL, Version INTEGER NOT NULL)");
            await setup.Database.ExecuteSqlRawAsync("CREATE TABLE batch_notes (Id INTEGER PRIMARY KEY, Text TEXT NOT NULL)");
            await test();
        }
        finally
        {
            await DropAsync();
        }
    }

    private static async Task<int> SaveAsync(DbContext context, bool async)
        => async ? await context.SaveChangesAsync() : context.SaveChanges();

    [TursoTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Inserts_updates_and_deletes_are_stored_with_the_right_keys(bool async)
        => RunAsync(async () =>
        {
            await using (var db = CreateContext())
            {
                for (var a = 1; a <= 5; a++)
                {
                    var author = new Author { Name = $"author {a}; @p0 'quoted'" };
                    author.Books.AddRange([new Book { Title = $"{a}.1" }, new Book { Title = $"{a}.2" }]);
                    db.Add(author);
                }

                Assert.Equal(15, await SaveAsync(db, async));
            }

            await using (var db = CreateContext())
            {
                var authors = await db.Authors.Include(a => a.Books).OrderBy(a => a.Id).ToListAsync();
                Assert.Equal(Enumerable.Range(1, 5).Select(a => $"author {a}; @p0 'quoted'"), authors.Select(a => a.Name));
                Assert.All(authors, a => Assert.Equal([$"{a.Id}.1", $"{a.Id}.2"], a.Books.Select(b => b.Title).Order()));

                authors[0].Name = "renamed";
                authors[1].Books[0].Title = "new title";
                db.RemoveRange(authors[2].Books);
                db.Remove(authors[2]);
                db.Add(new Author { Name = "added" });
                Assert.Equal(6, await SaveAsync(db, async));
            }

            await using (var db = CreateContext())
            {
                Assert.Equal(5, await db.Authors.CountAsync());
                Assert.Equal(8, await db.Books.CountAsync());
                Assert.True(await db.Authors.AnyAsync(a => a.Name == "renamed"));
                Assert.Equal(1, await db.Books.CountAsync(b => b.Title == "new title"));
            }
        });

    [TursoFact]
    public Task A_violated_constraint_reports_its_entity_and_stores_nothing()
        => RunAsync(async () =>
        {
            await using var db = CreateContext();
            var duplicate = new Author { Name = "same" };
            db.AddRange(new Author { Name = "first" }, new Author { Name = "same" }, duplicate, new Author { Name = "last" });

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

            Assert.Same(duplicate, Assert.Single(ex.Entries).Entity);
            Assert.StartsWith("SQLITE_CONSTRAINT", Assert.IsAssignableFrom<TursoException>(ex.InnerException).SqliteCode, StringComparison.Ordinal);
            await using var check = CreateContext();
            Assert.Equal(0, await check.Authors.CountAsync());
        });

    [TursoFact]
    public Task A_concurrency_conflict_reports_its_entity_and_stores_nothing()
        => RunAsync(async () =>
        {
            await using var db = CreateContext();
            var author = new Author { Name = "a" };
            author.Books.AddRange([new Book { Title = "1" }, new Book { Title = "2" }, new Book { Title = "3" }]);
            db.Add(author);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("UPDATE batch_books SET Version = 7 WHERE Title = '2'");

            author.Books.ForEach(b => b.Title += " changed");
            var ex = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());

            Assert.Same(author.Books[1], Assert.Single(ex.Entries).Entity);
            await using var check = CreateContext();
            Assert.Equal(["1", "2", "3"], await check.Books.OrderBy(b => b.Title).Select(b => b.Title).ToListAsync());
        });

    [TursoFact]
    public Task A_failure_inside_a_user_transaction_undoes_only_its_own_batch()
        => RunAsync(async () =>
        {
            await using var db = CreateContext();
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                db.AddRange(new Author { Name = "kept 1" }, new Author { Name = "kept 2" });
                await db.SaveChangesAsync();

                db.AddRange(new Author { Name = "undone" }, new Author { Name = "kept 1" });
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                await transaction.CommitAsync();
            }

            await using var check = CreateContext();
            Assert.Equal(["kept 1", "kept 2"], await check.Authors.OrderBy(a => a.Name).Select(a => a.Name).ToListAsync());
        });

    [TursoTheory]
    [InlineData(1)]
    [InlineData(3)]
    public Task A_table_without_RETURNING_gets_its_keys_too(int rows)
        => RunAsync(async () =>
        {
            await using var db = CreateContext();
            var notes = Enumerable.Range(1, rows).Select(i => new Note { Text = "note " + i }).ToArray();
            db.AddRange(notes.AsEnumerable());

            Assert.Equal(rows, await db.SaveChangesAsync());

            Assert.Equal(Enumerable.Range(1, rows).Select(i => (long)i), notes.Select(n => n.Id));
            notes[0].Text = "changed";
            Assert.Equal(1, await db.SaveChangesAsync());
            await using var check = CreateContext();
            Assert.Equal("changed", (await check.Notes.SingleAsync(n => n.Id == 1)).Text);
            Assert.Equal(rows, await check.Notes.CountAsync());
        });
}
