using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Entities;
using Turso.Sample.Api.Services;

namespace Turso.Sample.Api.Endpoints;

/// <summary>Endpoint per Order + OrderItem (n:1 con Customer, n:n con Product).</summary>
public static class OrderEndpoints
{
    public static WebApplication MapOrderEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/orders").WithTags("Orders");

        // Lista con filtri di base: ?customerId=1&status=paid&from=2026-01-01&to=2026-12-31&page=1&pageSize=20
        group.MapGet("/", async (OrderService svc, int? customerId, string? status, DateTime? from, DateTime? to,
                int page = 1, int pageSize = 20) =>
            {
                if (!string.IsNullOrWhiteSpace(status)
                    && !Enum.TryParse<OrderStatus>(status, ignoreCase: true, out _))
                {
                    return Results.BadRequest(new { error = $"Stato non valido: {status} (usa pending|paid|shipped|cancelled)." });
                }

                return Results.Ok(await svc.ListAsync(customerId, status, from, to, page, pageSize));
            })
            .WithName("ListOrders")
            .WithDescription("Filtri: customerId, status (pending|paid|shipped|cancelled), from, to, page, pageSize");

        // GetById con Include delle righe e dei prodotti (attraversa la n:n Order↔Product).
        group.MapGet("/{id:int}", async (int id, OrderService svc) =>
            {
                var order = await svc.GetByIdAsync(id);
                return order is null ? Results.NotFound() : Results.Ok(order);
            })
            .WithName("GetOrderById");

        // Creazione ordine con righe (decrementa lo stock dei prodotti).
        group.MapPost("/", async (CreateOrderRequest request, OrderService svc) =>
            {
                try
                {
                    var created = await svc.CreateAsync(request);
                    return Results.Created($"/api/orders/{created.Id}", created);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("CreateOrder");

        // Aggiornamento dello stato dell'ordine.
        group.MapPut("/{id:int}", async (int id, UpdateOrderRequest request, OrderService svc) =>
            {
                var updated = await svc.UpdateAsync(id, request);
                return updated is null ? Results.NotFound() : Results.Ok(updated);
            })
            .WithName("UpdateOrder");

        group.MapDelete("/{id:int}", async (int id, OrderService svc) =>
                await svc.DeleteAsync(id) ? Results.NoContent() : Results.NotFound())
            .WithName("DeleteOrder");

        // Ordini che contengono un dato prodotto (lato Product della n:n).
        group.MapGet("/by-product/{productId:int}", async (int productId, OrderService svc) =>
                Results.Ok(await svc.GetOrdersForProductAsync(productId)))
            .WithName("GetOrdersByProduct");

        // ------------------------------------------------------- OrderItem
        var items = app.MapGroup("/api/orders/{orderId:int}/items").WithTags("OrderItems");

        items.MapGet("/", async (int orderId, OrderItemService svc) =>
                Results.Ok(await svc.ListAsync(orderId)))
            .WithName("ListOrderItems");

        // GetById di una riga (chiave composita OrderId+ProductId).
        items.MapGet("/{productId:int}", async (int orderId, int productId, OrderItemService svc) =>
            {
                var item = await svc.GetAsync(orderId, productId);
                return item is null ? Results.NotFound() : Results.Ok(item);
            })
            .WithName("GetOrderItemById");

        // Aggiunta di una riga all'ordine (decrementa lo stock).
        items.MapPost("/", async (int orderId, CreateOrderItemRequest request, OrderItemService svc) =>
            {
                try
                {
                    var created = await svc.AddAsync(orderId, request);
                    return Results.Created($"/api/orders/{orderId}/items/{created.ProductId}", created);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("AddOrderItem");

        // Cambio quantità (aggiusta lo stock e ricalcola il totale).
        items.MapPut("/{productId:int}", async (int orderId, int productId, UpdateOrderItemRequest request,
                OrderItemService svc) =>
            {
                try
                {
                    var updated = await svc.UpdateAsync(orderId, productId, request.Quantity);
                    return updated is null ? Results.NotFound() : Results.Ok(updated);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("UpdateOrderItem");

        // Rimozione riga (ripristina lo stock).
        items.MapDelete("/{productId:int}", async (int orderId, int productId, OrderItemService svc) =>
            {
                try
                {
                    return await svc.RemoveAsync(orderId, productId) ? Results.NoContent() : Results.NotFound();
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { error = ex.Message });
                }
            })
            .WithName("DeleteOrderItem");

        return app;
    }
}
