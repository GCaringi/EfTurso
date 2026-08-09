namespace Turso.Sample.Api.Entities;

/// <summary>
/// Order line item — join entity of the n:n Order ↔ Product relationship.
/// Composite primary key (OrderId, ProductId) and payload (quantity, price at order time).
/// </summary>
public class OrderItem
{
    public int OrderId { get; set; }
    public int ProductId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }

    public Order? Order { get; set; }
    public Product? Product { get; set; }
}
