using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Data;

/// <summary>
/// The sample's DbContext. Fluent API configuration of all four cardinalities:
///   - 1:1  Customer ↔ CustomerProfile (unique FK on CustomerProfile.CustomerId)
///   - 1:n  Customer → Order
///   - n:1  Order → Customer (same relationship seen from the "n" side)
///   - n:n  Order ↔ Product through the OrderItem join entity (with payload)
/// </summary>
public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerProfile> CustomerProfiles => Set<CustomerProfile>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Email).HasMaxLength(320);
            entity.HasIndex(c => c.Email).IsUnique();
            entity.HasIndex(c => c.LastName);

            // 1:1 — Customer 1—1 CustomerProfile (the FK lives on CustomerProfile).
            entity.HasOne(c => c.Profile)
                .WithOne(p => p.Customer)
                .HasForeignKey<CustomerProfile>(p => p.CustomerId);

            // 1:n — Customer 1—n Order (mirrored on the Order side too).
            entity.HasMany(c => c.Orders)
                .WithOne(o => o.Customer)
                .HasForeignKey(o => o.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerProfile>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Bio).HasMaxLength(1000);
            // FK uniqueness: makes the 1:1 cardinality concrete.
            entity.HasIndex(p => p.CustomerId).IsUnique();
        });

        modelBuilder.Entity<Order>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.OrderNumber).HasMaxLength(32);
            entity.Property(o => o.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(o => o.TotalAmount);
            entity.HasIndex(o => o.OrderNumber).IsUnique();
            entity.HasIndex(o => o.OrderDate);
            entity.HasIndex(o => o.Status);

            // n:1 — Order n—1 Customer.
            entity.HasOne(o => o.Customer)
                .WithMany(c => c.Orders)
                .HasForeignKey(o => o.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);

            // n:n — Order n—n Product: the OrderItem join links the two entities.
            entity.HasMany(o => o.Items)
                .WithOne(i => i.Order)
                .HasForeignKey(i => i.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).HasMaxLength(200);
            entity.Property(p => p.Sku).HasMaxLength(32);
            entity.HasIndex(p => p.Sku).IsUnique();
            entity.HasIndex(p => p.Name);

            // Product side of the n:n.
            entity.HasMany(p => p.OrderItems)
                .WithOne(i => i.Product)
                .HasForeignKey(i => i.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderItem>(entity =>
        {
            // Composite primary key of the join entity.
            entity.HasKey(i => new { i.OrderId, i.ProductId });
            entity.Property(i => i.UnitPrice);
        });
    }
}
