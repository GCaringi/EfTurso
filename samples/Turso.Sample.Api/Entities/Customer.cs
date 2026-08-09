namespace Turso.Sample.Api.Entities;

/// <summary>
/// Customer — the "1" side of the 1:n relationship with <see cref="Order"/>
/// and the "1" side of the 1:1 relationship with <see cref="CustomerProfile"/>.
/// </summary>
public class Customer
{
    public int Id { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // 1:1 relationship — Customer 1—1 CustomerProfile (FK on CustomerProfile.CustomerId, unique).
    public CustomerProfile? Profile { get; set; }

    // 1:n relationship — a Customer can have many Orders.
    public ICollection<Order> Orders { get; set; } = new List<Order>();
}
