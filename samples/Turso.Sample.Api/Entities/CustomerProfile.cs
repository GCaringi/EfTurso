namespace Turso.Sample.Api.Entities;

/// <summary>
/// Customer profile — the dependent side of the 1:1 relationship with <see cref="Customer"/>.
/// The <see cref="CustomerId"/> FK is unique: a customer can have at most one profile.
/// </summary>
public class CustomerProfile
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public string Bio { get; set; } = string.Empty;
    public string LoyaltyLevel { get; set; } = "Bronze";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Customer? Customer { get; set; }
}
