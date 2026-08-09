namespace Turso.Sample.Api.Entities;

/// <summary>
/// Product — the "n" side of the n:n relationship with <see cref="Order"/> (through <see cref="OrderItem"/>).
/// </summary>
public class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int Stock { get; set; }

    public ICollection<OrderItem> OrderItems { get; set; } = new List<OrderItem>();
}
