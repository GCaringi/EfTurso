using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Services;

namespace Turso.Sample.Api.Endpoints;

/// <summary>CRUD + filter endpoints for Customer (1:1 with Profile, 1:n with Order).</summary>
public static class CustomerEndpoints
{
    public static WebApplication MapCustomerEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/customers").WithTags("Customers");

        // List with free-text filter (first name/last name/email) and paging.
        group.MapGet("/", async (CustomerService svc, string? search, int page = 1, int pageSize = 20) =>
                await svc.ListAsync(search, page, pageSize))
            .WithName("ListCustomers")
            .WithDescription("Filter: ?search=ada (first name, last name, or email), ?page=1&pageSize=20");

        // GetById with Include of the profile (1:1) and order count (1:n).
        group.MapGet("/{id:int}", async (int id, CustomerService svc) =>
            {
                var customer = await svc.GetByIdAsync(id);
                return customer is null ? Results.NotFound() : Results.Ok(customer);
            })
            .WithName("GetCustomerById");

        // Customer's orders — example of a query over the 1:n relationship.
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
