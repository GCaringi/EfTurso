using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Services;

namespace Turso.Sample.Api.Endpoints;

/// <summary>CRUD + filter endpoints for Product (the "n" side of the n:n relationship).</summary>
public static class ProductEndpoints
{
    public static WebApplication MapProductEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/products").WithTags("Products");

        // List with filters: ?search=turso&minPrice=10&maxPrice=100&inStockOnly=true&page=1&pageSize=20
        group.MapGet("/", async (ProductService svc, string? search, decimal? minPrice, decimal? maxPrice,
                bool? inStockOnly, int page = 1, int pageSize = 20) =>
                await svc.ListAsync(search, minPrice, maxPrice, inStockOnly, page, pageSize))
            .WithName("ListProducts")
            .WithDescription("Filters: search (name/SKU), minPrice, maxPrice, inStockOnly, page, pageSize");

        group.MapGet("/{id:int}", async (int id, ProductService svc) =>
            {
                var product = await svc.GetByIdAsync(id);
                return product is null ? Results.NotFound() : Results.Ok(product);
            })
            .WithName("GetProductById");

        group.MapPost("/", async (CreateProductRequest request, ProductService svc) =>
            {
                try
                {
                    var created = await svc.CreateAsync(request);
                    return Results.Created($"/api/products/{created.Id}", created);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("CreateProduct");

        group.MapPut("/{id:int}", async (int id, UpdateProductRequest request, ProductService svc) =>
            {
                try
                {
                    var updated = await svc.UpdateAsync(id, request);
                    return updated is null ? Results.NotFound() : Results.Ok(updated);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("UpdateProduct");

        group.MapDelete("/{id:int}", async (int id, ProductService svc) =>
            {
                try
                {
                    return await svc.DeleteAsync(id) ? Results.NoContent() : Results.NotFound();
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("DeleteProduct");

        return app;
    }
}
