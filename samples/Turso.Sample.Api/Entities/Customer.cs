namespace Turso.Sample.Api.Entities;

/// <summary>
/// Cliente — lato "1" della relazione 1:n con <see cref="Order"/>
/// e lato "1" della relazione 1:1 con <see cref="CustomerProfile"/>.
/// </summary>
public class Customer
{
    public int Id { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Relazione 1:1 — Customer 1—1 CustomerProfile (FK su CustomerProfile.CustomerId, unique).
    public CustomerProfile? Profile { get; set; }

    // Relazione 1:n — un Customer può avere molti Order.
    public ICollection<Order> Orders { get; set; } = new List<Order>();
}
