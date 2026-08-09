namespace Turso.Sample.Api.Entities;

/// <summary>Order status, stored as a string (e.g. "Pending") in the database.</summary>
public enum OrderStatus
{
    Pending,
    Paid,
    Shipped,
    Cancelled,
}

/// <summary>
/// Order — the "n" side of the n:1 relationship with <see cref="Customer"/>
/// and the "n" side of the n:n relationship with <see cref="Product"/> (through <see cref="OrderItem"/>).
/// </summary>
public class Order
{
    public int Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public int CustomerId { get; set; }
    public DateTime OrderDate { get; set; } = DateTime.UtcNow;
    public OrderStatus Status { get; set; } = OrderStatus.Pending;
    public decimal TotalAmount { get; set; }

    // n:1 relationship — Order n—1 Customer.
    public Customer? Customer { get; set; }

    // n:n relationship — Order n—n Product with payload (quantity and price) in the OrderItem join.
    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();
}
