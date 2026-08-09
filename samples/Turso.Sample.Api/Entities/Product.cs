namespace Turso.Sample.Api.Entities;

/// <summary>
/// Prodotto — lato "n" della relazione n:n con <see cref="Order"/> (attraverso <see cref="OrderItem"/>).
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
