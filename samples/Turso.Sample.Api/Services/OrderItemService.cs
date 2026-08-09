using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Data;
using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Services;

/// <summary>
/// CRUD sulle righe d'ordine (OrderItem — la join entity della relazione n:n Order ↔ Product).
/// Ogni modifica aggiorna lo stock del prodotto e ricalcola il totale dell'ordine.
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
            throw new InvalidOperationException("La quantità deve essere maggiore di zero.");
        }

        var order = await db.Orders.FindAsync(orderId)
            ?? throw new InvalidOperationException($"L'ordine {orderId} non esiste.");

        var product = await db.Products.FindAsync(request.ProductId)
            ?? throw new InvalidOperationException($"Il prodotto {request.ProductId} non esiste.");

        if (product.Stock < request.Quantity)
        {
            throw new InvalidOperationException($"Stock insufficiente per {product.Name} (disponibili {product.Stock}).");
        }

        if (await db.OrderItems.AnyAsync(i => i.OrderId == orderId && i.ProductId == request.ProductId))
        {
            throw new InvalidOperationException("Il prodotto è già presente nell'ordine; usa PUT per cambiare la quantità.");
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
        order.TotalAmount += item.Quantity * item.UnitPrice; // aggiornamento incrementale (la riga non è ancora in DB)
        await db.SaveChangesAsync();

        return new OrderItemDto(item.OrderId, item.ProductId, product.Name, item.Quantity, item.UnitPrice,
            item.Quantity * item.UnitPrice);
    }

    public async Task<OrderItemDto?> UpdateAsync(int orderId, int productId, int quantity)
    {
        if (quantity <= 0)
        {
            throw new InvalidOperationException("La quantità deve essere maggiore di zero.");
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
            throw new InvalidOperationException($"Stock insufficiente per {item.Product.Name} (disponibili {item.Product.Stock}).");
        }

        item.Product.Stock -= delta;
        item.Quantity = quantity;

        var order = await db.Orders.FindAsync(orderId)
            ?? throw new InvalidOperationException($"L'ordine {orderId} non esiste.");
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

        item.Product!.Stock += item.Quantity; // ripristina lo stock

        var order = await db.Orders.FindAsync(orderId)
            ?? throw new InvalidOperationException($"L'ordine {orderId} non esiste.");
        order.TotalAmount -= item.Quantity * item.UnitPrice;
        db.OrderItems.Remove(item);
        await db.SaveChangesAsync();
        return true;
    }
}
