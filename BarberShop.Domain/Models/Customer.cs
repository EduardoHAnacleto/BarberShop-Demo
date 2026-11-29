namespace BarberShop.Domain.Models;

public class Customer 
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;
    // Null when it was never given. It used to default to DateTime.MinValue,
    // so every customer created without one (every booking made through
    // /book) was listed in the admin as born on Jan 01, 0001, sorted as the
    // oldest customer, and exported to CSV with that date.
    public DateTime? DateOfBirth { get; set; }
    public string Email { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUpdatedAt { get; set; } = DateTime.UtcNow;

}
