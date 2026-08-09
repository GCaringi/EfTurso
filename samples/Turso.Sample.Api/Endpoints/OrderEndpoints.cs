using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Entities;
using Turso.Sample.Api.Services;

namespace Turso.Sample.Api.Endpoints;

/// <summary>Endpoints for Order + OrderItem (n:1 with Customer, n:n with Product).</summary>
public static class OrderEndpoints
{
    public static WebApplication MapOrderEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/orders").WithTags("Orders");

        // List with basic filters: ?customerId=1&status=paid&from=2026-01-01&to=2026-12-31&page=1&pageSize=20
        group.MapGet("/", async (OrderService svc, int? customerId, string? status, DateTime? from, DateTime? to,
                int page = 1, int pageSize = 20) =>
            {
                if (!string.IsNullOrWhiteSpace(status)
                    && !Enum.TryParse<OrderStatus>(status, ignoreCase: true, out _))
                {
                    return Results.BadRequest(new { error = $"Invalid status: {status} (use pending|paid|shipped|cancelled)." });
                }

                return Results.Ok(await svc.ListAsync(customerId, status, from, to, page, pageSize));
            })
            .WithName("ListOrders")
            .WithDescription("Filters: customerId, status (pending|paid|shipped|cancelled), from, to, page, pageSize");

        // GetById with Include of the line items and products (traverses the n:n Order↔Product).
        group.MapGet("/{id:int}", async (int id, OrderService svc) =>
            {
                var order = await svc.GetByIdAsync(id);
                return order is null ? Results.NotFound() : Results.Ok(order);
            })
            .WithName("GetOrderById");

        // Create an order with line items (decrements product stock).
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

        // Update the order status.
        group.MapPut("/{id:int}", async (int id, UpdateOrderRequest request, OrderService svc) =>
            {
                var updated = await svc.UpdateAsync(id, request);
                return updated is null ? Results.NotFound() : Results.Ok(updated);
            })
            .WithName("UpdateOrder");

        group.MapDelete("/{id:int}", async (int id, OrderService svc) =>
                await svc.DeleteAsync(id) ? Results.NoContent() : Results.NotFound())
            .WithName("DeleteOrder");

        // Orders that contain a given product (Product side of the n:n).
        group.MapGet("/by-product/{productId:int}", async (int productId, OrderService svc) =>
                Results.Ok(await svc.GetOrdersForProductAsync(productId)))
            .WithName("GetOrdersByProduct");

        // ------------------------------------------------------- OrderItem
        var items = app.MapGroup("/api/orders/{orderId:int}/items").WithTags("OrderItems");

        items.MapGet("/", async (int orderId, OrderItemService svc) =>
                Results.Ok(await svc.ListAsync(orderId)))
            .WithName("ListOrderItems");

        // GetById of a line item (composite key OrderId+ProductId).
        items.MapGet("/{productId:int}", async (int orderId, int productId, OrderItemService svc) =>
            {
                var item = await svc.GetAsync(orderId, productId);
                return item is null ? Results.NotFound() : Results.Ok(item);
            })
            .WithName("GetOrderItemById");

        // Add a line item to the order (decrements stock).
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

        // Change quantity (adjusts stock and recalculates the total).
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

        // Remove a line item (restores stock).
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
