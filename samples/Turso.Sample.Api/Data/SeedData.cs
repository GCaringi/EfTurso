using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Data;

/// <summary>
/// Demo data inserted on first launch (only if the database is empty), so you can
/// try the API, filters, and relationships right away. Idempotent: does nothing if a
/// Customer already exists.
/// </summary>
public static class SeedData
{
    public static async Task SeedAsync(AppDbContext db)
    {
        if (await db.Customers.AnyAsync())
        {
            return;
        }

        var ada = new Customer
        {
            FirstName = "Ada",
            LastName = "Lovelace",
            Email = "ada@example.com",
            Profile = new CustomerProfile
            {
                Bio = "First programmer and first Turso customer.",
                LoyaltyLevel = "Gold",
            },
        };

        var grace = new Customer
        {
            FirstName = "Grace",
            LastName = "Hopper",
            Email = "grace@example.com",
            Profile = new CustomerProfile
            {
                Bio = "Rear Admiral and compiler pioneer.",
                LoyaltyLevel = "Silver",
            },
        };

        var alan = new Customer
        {
            FirstName = "Alan",
            LastName = "Turing",
            Email = "alan@example.com",
            Profile = new CustomerProfile
            {
                Bio = "Father of theoretical computer science.",
                LoyaltyLevel = "Bronze",
            },
        };

        var products = new[]
        {
            new Product { Name = "Turso Starter", Sku = "TRS-001", Price = 9.99m, Stock = 100 },
            new Product { Name = "Turso Pro", Sku = "TRS-002", Price = 49.99m, Stock = 50 },
            new Product { Name = "Turso Enterprise", Sku = "TRS-003", Price = 199.99m, Stock = 10 },
            new Product { Name = "Hrana Handbook", Sku = "BK-001", Price = 24.50m, Stock = 200 },
            new Product { Name = "EF Core Cookbook", Sku = "BK-002", Price = 32.00m, Stock = 150 },
        };

        var orders = new[]
        {
            new Order
            {
                OrderNumber = $"ORD-{DateTime.UtcNow:yyyyMMdd}-0001",
                Customer = ada,
                Status = OrderStatus.Paid,
                Items =
                {
                    new OrderItem { Product = products[0], Quantity = 2, UnitPrice = products[0].Price },
                    new OrderItem { Product = products[3], Quantity = 1, UnitPrice = products[3].Price },
                },
            },
            new Order
            {
                OrderNumber = $"ORD-{DateTime.UtcNow:yyyyMMdd}-0002",
                Customer = grace,
                Status = OrderStatus.Pending,
                Items =
                {
                    new OrderItem { Product = products[1], Quantity = 1, UnitPrice = products[1].Price },
                },
            },
        };

        // TotalAmount computed as the sum of the line items (same as OrderService.CreateAsync).
        foreach (var order in orders)
        {
            order.TotalAmount = order.Items.Sum(i => i.Quantity * i.UnitPrice);
        }

        // Stock consistency: as in OrderService.CreateAsync, order line items
        // "consume" stock (an ordered product has its Stock reduced).
        foreach (var item in orders.SelectMany(o => o.Items))
        {
            item.Product!.Stock -= item.Quantity;
        }

        db.Customers.AddRange(ada, grace, alan);
        db.Products.AddRange(products);
        db.Orders.AddRange(orders);

        await db.SaveChangesAsync();
    }
}
