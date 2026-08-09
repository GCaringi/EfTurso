namespace Turso.Sample.Api.Entities;

/// <summary>
/// Profilo del cliente — lato dipendente della relazione 1:1 con <see cref="Customer"/>.
/// La FK <see cref="CustomerId"/> è univoca: un cliente può avere al più un profilo.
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
