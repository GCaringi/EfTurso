using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Services;

namespace Turso.Sample.Api.Endpoints;

/// <summary>Endpoint CRUD + filtri per Customer (1:1 con Profile, 1:n con Order).</summary>
public static class CustomerEndpoints
{
    public static WebApplication MapCustomerEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/customers").WithTags("Customers");

        // Lista con filtro libero (nome/cognome/email) e paginazione.
        group.MapGet("/", async (CustomerService svc, string? search, int page = 1, int pageSize = 20) =>
                await svc.ListAsync(search, page, pageSize))
            .WithName("ListCustomers")
            .WithDescription("Filtro: ?search=ada (nome, cognome o email), ?page=1&pageSize=20");

        // GetById con Include del profilo (1:1) e conteggio ordini (1:n).
        group.MapGet("/{id:int}", async (int id, CustomerService svc) =>
            {
                var customer = await svc.GetByIdAsync(id);
                return customer is null ? Results.NotFound() : Results.Ok(customer);
            })
            .WithName("GetCustomerById");

        // Ordini del cliente — esempio di query sulla relazione 1:n.
        group.MapGet("/{id:int}/orders", async (int id, CustomerService svc) =>
            {
                var orders = await svc.GetOrdersAsync(id);
                return orders is null ? Results.NotFound() : Results.Ok(orders);
            })
            .WithName("GetCustomerOrders");

        group.MapPost("/", async (CreateCustomerRequest request, CustomerService svc) =>
            {
                try
                {
                    var created = await svc.CreateAsync(request);
                    return Results.Created($"/api/customers/{created.Id}", created);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("CreateCustomer");

        group.MapPut("/{id:int}", async (int id, UpdateCustomerRequest request, CustomerService svc) =>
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
            .WithName("UpdateCustomer");

        group.MapDelete("/{id:int}", async (int id, CustomerService svc) =>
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
            .WithName("DeleteCustomer");

        return app;
    }
}
