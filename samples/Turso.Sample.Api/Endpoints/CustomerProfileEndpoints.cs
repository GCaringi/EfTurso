using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Services;

namespace Turso.Sample.Api.Endpoints;

/// <summary>Endpoint CRUD per CustomerProfile (relazione 1:1).</summary>
public static class CustomerProfileEndpoints
{
    public static WebApplication MapCustomerProfileEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/profiles").WithTags("CustomerProfiles");

        // Lista con filtro opzionale sul cliente: ?customerId=1.
        group.MapGet("/", async (int? customerId, CustomerProfileService svc) =>
                await svc.ListAsync(customerId))
            .WithName("ListCustomerProfiles");

        group.MapGet("/{id:int}", async (int id, CustomerProfileService svc) =>
            {
                var profile = await svc.GetByIdAsync(id);
                return profile is null ? Results.NotFound() : Results.Ok(profile);
            })
            .WithName("GetCustomerProfileById");

        group.MapPost("/", async (CreateCustomerProfileRequest request, CustomerProfileService svc) =>
            {
                try
                {
                    var created = await svc.CreateAsync(request);
                    return Results.Created($"/api/profiles/{created.Id}", created);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("CreateCustomerProfile");

        group.MapPut("/{id:int}", async (int id, UpdateCustomerProfileRequest request, CustomerProfileService svc) =>
            {
                var updated = await svc.UpdateAsync(id, request);
                return updated is null ? Results.NotFound() : Results.Ok(updated);
            })
            .WithName("UpdateCustomerProfile");

        group.MapDelete("/{id:int}", async (int id, CustomerProfileService svc) =>
                await svc.DeleteAsync(id) ? Results.NoContent() : Results.NotFound())
            .WithName("DeleteCustomerProfile");

        return app;
    }
}
