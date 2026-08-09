using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Data;
using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Services;

/// <summary>
/// Query e comandi sui Customer. Nessun repository: il DbContext è iniettato direttamente.
/// </summary>
public class CustomerService(AppDbContext db)
{
    /// <summary>Lista paginata con filtro libero su nome/cognome/email.</summary>
    public async Task<PagedResult<CustomerDto>> ListAsync(string? search, int page, int pageSize)
    {
        var query = db.Customers.AsNoTracking();

        page = page < 1 ? 1 : page;
        pageSize = pageSize is < 1 or > 100 ? 20 : pageSize;

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(c =>
                EF.Functions.Like(c.FirstName, pattern)
                || EF.Functions.Like(c.LastName, pattern)
                || EF.Functions.Like(c.Email, pattern));
        }

        var total = await query.CountAsync();
        var items = await query
            .OrderBy(c => c.LastName).ThenBy(c => c.FirstName)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => new CustomerDto(c.Id, c.FirstName, c.LastName, c.Email, c.CreatedAt))
            .ToListAsync();

        return new PagedResult<CustomerDto>(items, total, page, pageSize);
    }

    /// <summary>GetById con Include sulla relazione 1:1 (Profile) e conteggio ordini (1:n).</summary>
    public async Task<CustomerDetailDto?> GetByIdAsync(int id)
    {
        return await db.Customers
            .AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new CustomerDetailDto(
                new CustomerDto(c.Id, c.FirstName, c.LastName, c.Email, c.CreatedAt),
                c.Profile == null
                    ? null
                    : new CustomerProfileDto(c.Profile.Id, c.Profile.CustomerId, c.Profile.Bio, c.Profile.LoyaltyLevel, c.Profile.UpdatedAt),
                c.Orders.Count))
            .FirstOrDefaultAsync();
    }

    /// <summary>Ordini di un cliente (esempio di query sulla relazione 1:n); null se il cliente non esiste.</summary>
    public async Task<List<OrderDto>?> GetOrdersAsync(int customerId)
    {
        if (!await db.Customers.AnyAsync(c => c.Id == customerId))
        {
            return null;
        }

        return await db.Orders
            .AsNoTracking()
            .Where(o => o.CustomerId == customerId)
            .OrderByDescending(o => o.OrderDate)
            .Select(o => new OrderDto(
                o.Id, o.OrderNumber, o.CustomerId, o.Customer!.FirstName + " " + o.Customer.LastName,
                o.OrderDate, o.Status.ToString(), o.TotalAmount, o.Items.Count))
            .ToListAsync();
    }

    public async Task<CustomerDto> CreateAsync(CreateCustomerRequest request)
    {
        if (await db.Customers.AnyAsync(c => c.Email == request.Email))
        {
            throw new InvalidOperationException($"Esiste già un cliente con email {request.Email}.");
        }

        var customer = new Customer
        {
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Email = request.Email.Trim(),
        };

        db.Customers.Add(customer);
        await db.SaveChangesAsync();

        return new CustomerDto(customer.Id, customer.FirstName, customer.LastName, customer.Email, customer.CreatedAt);
    }

    public async Task<CustomerDto?> UpdateAsync(int id, UpdateCustomerRequest request)
    {
        var customer = await db.Customers.FindAsync(id);
        if (customer is null)
        {
            return null;
        }

        if (await db.Customers.AnyAsync(c => c.Email == request.Email && c.Id != id))
        {
            throw new InvalidOperationException($"Esiste già un cliente con email {request.Email}.");
        }

        customer.FirstName = request.FirstName.Trim();
        customer.LastName = request.LastName.Trim();
        customer.Email = request.Email.Trim();

        await db.SaveChangesAsync();

        return new CustomerDto(customer.Id, customer.FirstName, customer.LastName, customer.Email, customer.CreatedAt);
    }

    /// <summary>Delete: fallisce con un errore se il cliente ha ordini (FK Restrict).</summary>
    public async Task<bool> DeleteAsync(int id)
    {
        var customer = await db.Customers.FindAsync(id);
        if (customer is null)
        {
            return false;
        }

        if (await db.Orders.AnyAsync(o => o.CustomerId == id))
        {
            throw new InvalidOperationException("Impossibile eliminare un cliente che ha ordini (relazione 1:n).");
        }

        db.Customers.Remove(customer);
        await db.SaveChangesAsync();
        return true;
    }
}
