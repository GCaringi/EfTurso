using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Data;
using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Services;

/// <summary>CRUD sugli Order (relazione n:1 con Customer e n:n con Product via OrderItem).</summary>
public class OrderService(AppDbContext db)
{
    /// <summary>Lista paginata con filtri di base: cliente, stato, intervallo di date.</summary>
    public async Task<PagedResult<OrderDto>> ListAsync(
        int? customerId, string? status, DateTime? from, DateTime? to, int page, int pageSize)
    {
        var query = db.Orders.AsNoTracking();

        page = page < 1 ? 1 : page;
        pageSize = pageSize is < 1 or > 100 ? 20 : pageSize;

        if (customerId.HasValue)
        {
            query = query.Where(o => o.CustomerId == customerId.Value);
        }

        if (!string.IsNullOrWhiteSpace(status)
            && Enum.TryParse<OrderStatus>(status, ignoreCase: true, out var parsedStatus))
        {
            query = query.Where(o => o.Status == parsedStatus);
        }

        if (from.HasValue)
        {
            query = query.Where(o => o.OrderDate >= from.Value);
        }

        if (to.HasValue)
        {
            query = query.Where(o => o.OrderDate <= to.Value);
        }

        var total = await query.CountAsync();
        var items = await query
            .OrderByDescending(o => o.OrderDate)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(o => new OrderDto(
                o.Id, o.OrderNumber, o.CustomerId, o.Customer!.FirstName + " " + o.Customer.LastName,
                o.OrderDate, o.Status.ToString(), o.TotalAmount, o.Items.Count))
            .ToListAsync();

        return new PagedResult<OrderDto>(items, total, page, pageSize);
    }

    /// <summary>GetById con Include delle righe e dei prodotti (attraversa la n:n).</summary>
    public async Task<OrderDetailDto?> GetByIdAsync(int id)
    {
        return await db.Orders
            .AsNoTracking()
            .Include(o => o.Customer)
            .Include(o => o.Items).ThenInclude(i => i.Product)
            .Where(o => o.Id == id)
            .Select(o => new OrderDetailDto(
                new OrderDto(
                    o.Id, o.OrderNumber, o.CustomerId, o.Customer!.FirstName + " " + o.Customer.LastName,
                    o.OrderDate, o.Status.ToString(), o.TotalAmount, o.Items.Count),
                o.Items
                    .OrderBy(i => i.Product!.Name)
                    .Select(i => new OrderItemDto(
                        i.OrderId, i.ProductId, i.Product!.Name, i.Quantity, i.UnitPrice,
                        i.Quantity * i.UnitPrice))
                    .ToList()))
            .FirstOrDefaultAsync();
    }

    /// <summary>Crea un ordine con le sue righe, decrementando lo stock dei prodotti.</summary>
    public async Task<OrderDto> CreateAsync(CreateOrderRequest request)
    {
        var customer = await db.Customers.FindAsync(request.CustomerId)
            ?? throw new InvalidOperationException($"Il cliente {request.CustomerId} non esiste.");

        var duplicates = request.Items
            .GroupBy(i => i.ProductId)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException($"Il prodotto {duplicates[0]} è presente più volte nello stesso ordine.");
        }

        var items = new List<OrderItem>();
        foreach (var line in request.Items)
        {
            if (line.Quantity <= 0)
            {
                throw new InvalidOperationException($"La quantità del prodotto {line.ProductId} deve essere maggiore di zero.");
            }

            var product = await db.Products.FindAsync(line.ProductId)
                ?? throw new InvalidOperationException($"Il prodotto {line.ProductId} non esiste.");

            if (product.Stock < line.Quantity)
            {
                throw new InvalidOperationException($"Stock insufficiente per {product.Name} (disponibili {product.Stock}).");
            }

            product.Stock -= line.Quantity;
            items.Add(new OrderItem { ProductId = product.Id, Quantity = line.Quantity, UnitPrice = product.Price });
        }

        var order = new Order
        {
            OrderNumber = $"ORD-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..24],
            CustomerId = customer.Id,
            Status = request.Status ?? OrderStatus.Pending,
            TotalAmount = items.Sum(i => i.Quantity * i.UnitPrice),
            Items = items,
        };

        db.Orders.Add(order);
        await db.SaveChangesAsync();

        return new OrderDto(
            order.Id, order.OrderNumber, order.CustomerId, $"{customer.FirstName} {customer.LastName}",
            order.OrderDate, order.Status.ToString(), order.TotalAmount, order.Items.Count);
    }

    public async Task<OrderDto?> UpdateAsync(int id, UpdateOrderRequest request)
    {
        var order = await db.Orders.Include(o => o.Customer).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
        {
            return null;
        }

        order.Status = request.Status;
        await db.SaveChangesAsync();

        return new OrderDto(
            order.Id, order.OrderNumber, order.CustomerId, $"{order.Customer!.FirstName} {order.Customer.LastName}",
            order.OrderDate, order.Status.ToString(), order.TotalAmount, order.Items.Count);
    }

    public async Task<bool> DeleteAsync(int id)
    {
        var order = await db.Orders
            .Include(o => o.Items).ThenInclude(i => i.Product)
            .FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
        {
            return false;
        }

        foreach (var item in order.Items)
        {
            item.Product!.Stock += item.Quantity; // ripristina lo stock
        }

        db.Orders.Remove(order); // le OrderItem vengono eliminate in cascata
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>Ordini che contengono un dato prodotto (lato Product della relazione n:n).</summary>
    public async Task<List<OrderDto>> GetOrdersForProductAsync(int productId)
    {
        return await db.OrderItems
            .AsNoTracking()
            .Where(i => i.ProductId == productId)
            .Select(i => new OrderDto(
                i.Order!.Id, i.Order.OrderNumber, i.Order.CustomerId,
                i.Order.Customer!.FirstName + " " + i.Order.Customer.LastName,
                i.Order.OrderDate, i.Order.Status.ToString(), i.Order.TotalAmount, i.Order.Items.Count))
            .ToListAsync();
    }
}
