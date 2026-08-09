using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Data;
using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Services;

/// <summary>
/// CRUD for order line items (OrderItem — the join entity of the n:n Order ↔ Product relationship).
/// Every change updates the product's stock and recalculates the order total.
/// </summary>
public class OrderItemService(AppDbContext db)
{
    public async Task<List<OrderItemDto>> ListAsync(int orderId)
    {
        return await db.OrderItems
            .AsNoTracking()
            .Where(i => i.OrderId == orderId)
            .Select(i => new OrderItemDto(
                i.OrderId, i.ProductId, i.Product!.Name, i.Quantity, i.UnitPrice, i.Quantity * i.UnitPrice))
            .OrderBy(i => i.ProductName)
            .ToListAsync();
    }

    public async Task<OrderItemDto?> GetAsync(int orderId, int productId)
    {
        return await db.OrderItems
            .AsNoTracking()
            .Where(i => i.OrderId == orderId && i.ProductId == productId)
            .Select(i => new OrderItemDto(
                i.OrderId, i.ProductId, i.Product!.Name, i.Quantity, i.UnitPrice, i.Quantity * i.UnitPrice))
            .FirstOrDefaultAsync();
    }

    public async Task<OrderItemDto> AddAsync(int orderId, CreateOrderItemRequest request)
    {
        if (request.Quantity <= 0)
        {
            throw new InvalidOperationException("The quantity must be greater than zero.");
        }

        var order = await db.Orders.FindAsync(orderId)
            ?? throw new InvalidOperationException($"Order {orderId} does not exist.");

        var product = await db.Products.FindAsync(request.ProductId)
            ?? throw new InvalidOperationException($"Product {request.ProductId} does not exist.");

        if (product.Stock < request.Quantity)
        {
            throw new InvalidOperationException($"Insufficient stock for {product.Name} ({product.Stock} available).");
        }

        if (await db.OrderItems.AnyAsync(i => i.OrderId == orderId && i.ProductId == request.ProductId))
        {
            throw new InvalidOperationException("The product is already in the order; use PUT to change the quantity.");
        }

        product.Stock -= request.Quantity;

        var item = new OrderItem
        {
            OrderId = orderId,
            ProductId = request.ProductId,
            Quantity = request.Quantity,
            UnitPrice = product.Price,
        };

        db.OrderItems.Add(item);
        order.TotalAmount += item.Quantity * item.UnitPrice; // incremental update (the row isn't in the DB yet)
        await db.SaveChangesAsync();

        return new OrderItemDto(item.OrderId, item.ProductId, product.Name, item.Quantity, item.UnitPrice,
            item.Quantity * item.UnitPrice);
    }

    public async Task<OrderItemDto?> UpdateAsync(int orderId, int productId, int quantity)
    {
        if (quantity <= 0)
        {
            throw new InvalidOperationException("The quantity must be greater than zero.");
        }

        var item = await db.OrderItems
            .Include(i => i.Product)
            .FirstOrDefaultAsync(i => i.OrderId == orderId && i.ProductId == productId);
        if (item is null)
        {
            return null;
        }

        var delta = quantity - item.Quantity;
        if (item.Product!.Stock < delta)
        {
            throw new InvalidOperationException($"Insufficient stock for {item.Product.Name} ({item.Product.Stock} available).");
        }

        item.Product.Stock -= delta;
        item.Quantity = quantity;

        var order = await db.Orders.FindAsync(orderId)
            ?? throw new InvalidOperationException($"Order {orderId} does not exist.");
        order.TotalAmount += delta * item.UnitPrice;
        await db.SaveChangesAsync();

        return new OrderItemDto(item.OrderId, item.ProductId, item.Product.Name, item.Quantity, item.UnitPrice,
            item.Quantity * item.UnitPrice);
    }

    public async Task<bool> RemoveAsync(int orderId, int productId)
    {
        var item = await db.OrderItems
            .Include(i => i.Product)
            .FirstOrDefaultAsync(i => i.OrderId == orderId && i.ProductId == productId);
        if (item is null)
        {
            return false;
        }

        item.Product!.Stock += item.Quantity; // restore stock

        var order = await db.Orders.FindAsync(orderId)
            ?? throw new InvalidOperationException($"Order {orderId} does not exist.");
        order.TotalAmount -= item.Quantity * item.UnitPrice;
        db.OrderItems.Remove(item);
        await db.SaveChangesAsync();
        return true;
    }
}
