namespace Turso.Sample.Api.Entities;

/// <summary>
/// Riga d'ordine — join entity della relazione n:n Order ↔ Product.
/// Chiave primaria composita (OrderId, ProductId) e payload (quantità, prezzo al momento dell'ordine).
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
