using Microsoft.EntityFrameworkCore;
using Turso.EntityFrameworkCore;

// ============================================================
// Turso.Sample.Blog — Demo console app for the Turso EF Core provider
// ============================================================
// This sample demonstrates the canonical smoke test from the project spec:
//   Include + FirstOrDefaultAsync with navigation properties.
//
// Prerequisites:
//   - A local sqld instance running at http://localhost:8080
//     (docker run -p 8080:8080 -e SQLD_NODE=primary ghcr.io/tursodatabase/libsql-server:latest)
//   - Or a Turso Cloud database with a valid token
// ============================================================

// Configure the connection string (adjust for your environment)
const string ConnectionString = "Server=http://localhost:8080";

var optionsBuilder = new DbContextOptionsBuilder<BlogDbContext>();
optionsBuilder.UseTurso(ConnectionString);

// WARNING: This sample is a placeholder — the Turso EF Core provider
// is under development. Once the provider is functional (Phase 3),
// this code will work as shown.

// using var db = new BlogDbContext(optionsBuilder.Options);
// await db.Database.EnsureCreatedAsync();
//
// var user = await db.Users
//     .Include(u => u.UserDetail)
//     .FirstOrDefaultAsync(u => u.Id == 1);
//
// Console.WriteLine(user is not null
//     ? $"Found user: {user.Name}"
//     : "No user found.");

Console.WriteLine("Turso.Sample.Blog — ready.");
Console.WriteLine($"Configured for: {ConnectionString}");
Console.WriteLine("(Provider implementation in progress — see AGENT_TURSO.md for roadmap)");

public class BlogDbContext : DbContext
{
    public BlogDbContext(DbContextOptions<BlogDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<UserDetail> UserDetails => Set<UserDetail>();
    public DbSet<Post> Posts => Set<Post>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.UserDetail)
                  .WithOne(e => e.User)
                  .HasForeignKey<UserDetail>(e => e.UserId);
            entity.HasMany(e => e.Posts)
                  .WithOne(e => e.Author)
                  .HasForeignKey(e => e.AuthorId);
        });

        modelBuilder.Entity<UserDetail>(entity =>
        {
            entity.HasKey(e => e.Id);
        });

        modelBuilder.Entity<Post>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.CreatedAt);
        });
    }
}

public class User
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;

    public UserDetail? UserDetail { get; set; }
    public ICollection<Post> Posts { get; set; } = new List<Post>();
}

public class UserDetail
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Bio { get; set; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;

    public User? User { get; set; }
}

public class Post
{
    public int Id { get; set; }
    public int AuthorId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public User? Author { get; set; }
}
