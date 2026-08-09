using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Data;
using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Services;

/// <summary>CRUD sui Product (lato "n" della relazione n:n con Order).</summary>
public class ProductService(AppDbContext db)
{
    /// <summary>
    /// Lista paginata con filtri di base: ricerca per nome/SKU e range di prezzo.
    /// I confronti su decimal vengono riscritti dal provider come CAST(AS REAL) (vedi
    /// TursoSqlTranslatingExpressionVisitor), quindi funzionano su Turso Cloud.
    /// </summary>
    public async Task<PagedResult<ProductDto>> ListAsync(
        string? search, decimal? minPrice, decimal? maxPrice, bool? inStockOnly, int page, int pageSize)
    {
        var query = db.Products.AsNoTracking();

        page = page < 1 ? 1 : page;
        pageSize = pageSize is < 1 or > 100 ? 20 : pageSize;

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            query = query.Where(p => EF.Functions.Like(p.Name, pattern) || EF.Functions.Like(p.Sku, pattern));
        }

        if (minPrice.HasValue)
        {
            query = query.Where(p => p.Price >= minPrice.Value);
        }

        if (maxPrice.HasValue)
        {
            query = query.Where(p => p.Price <= maxPrice.Value);
        }

        if (inStockOnly == true)
        {
            query = query.Where(p => p.Stock > 0);
        }

        var total = await query.CountAsync();
        var items = await query
            .OrderBy(p => p.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(p => new ProductDto(p.Id, p.Name, p.Sku, p.Price, p.Stock))
            .ToListAsync();

        return new PagedResult<ProductDto>(items, total, page, pageSize);
    }

    public async Task<ProductDto?> GetByIdAsync(int id)
    {
        return await db.Products
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new ProductDto(p.Id, p.Name, p.Sku, p.Price, p.Stock))
            .FirstOrDefaultAsync();
    }

    public async Task<ProductDto> CreateAsync(CreateProductRequest request)
    {
        if (await db.Products.AnyAsync(p => p.Sku == request.Sku))
        {
            throw new InvalidOperationException($"Esiste già un prodotto con SKU {request.Sku}.");
        }

        var product = new Product
        {
            Name = request.Name.Trim(),
            Sku = request.Sku.Trim(),
            Price = request.Price,
            Stock = request.Stock,
        };

        db.Products.Add(product);
        await db.SaveChangesAsync();

        return new ProductDto(product.Id, product.Name, product.Sku, product.Price, product.Stock);
    }

    public async Task<ProductDto?> UpdateAsync(int id, UpdateProductRequest request)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null)
        {
            return null;
        }

        if (await db.Products.AnyAsync(p => p.Sku == request.Sku && p.Id != id))
        {
            throw new InvalidOperationException($"Esiste già un prodotto con SKU {request.Sku}.");
        }

        product.Name = request.Name.Trim();
        product.Sku = request.Sku.Trim();
        product.Price = request.Price;
        product.Stock = request.Stock;

        await db.SaveChangesAsync();

        return new ProductDto(product.Id, product.Name, product.Sku, product.Price, product.Stock);
    }

    /// <summary>Delete: fallisce con un errore se il prodotto è presente in qualche ordine (n:n).</summary>
    public async Task<bool> DeleteAsync(int id)
    {
        var product = await db.Products.FindAsync(id);
        if (product is null)
        {
            return false;
        }

        if (await db.OrderItems.AnyAsync(i => i.ProductId == id))
        {
            throw new InvalidOperationException("Impossibile eliminare un prodotto presente in un ordine (relazione n:n).");
        }

        db.Products.Remove(product);
        await db.SaveChangesAsync();
        return true;
    }
}
