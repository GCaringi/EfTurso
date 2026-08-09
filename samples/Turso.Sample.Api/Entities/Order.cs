namespace Turso.Sample.Api.Entities;

/// <summary>Stato dell'ordine, salvato come stringa (es. "Pending") nel database.</summary>
public enum OrderStatus
{
    Pending,
    Paid,
    Shipped,
    Cancelled,
}

/// <summary>
/// Ordine — lato "n" della relazione n:1 con <see cref="Customer"/>
/// e lato "n" della relazione n:n con <see cref="Product"/> (attraverso <see cref="OrderItem"/>).
/// </summary>
public class Order
{
    public int Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public int CustomerId { get; set; }
    public DateTime OrderDate { get; set; } = DateTime.UtcNow;
    public OrderStatus Status { get; set; } = OrderStatus.Pending;
    public decimal TotalAmount { get; set; }

    // Relazione n:1 — Order n—1 Customer.
    public Customer? Customer { get; set; }

    // Relazione n:n — Order n—n Product con payload (quantità e prezzo) nella join OrderItem.
    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();
}
