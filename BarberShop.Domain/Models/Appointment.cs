namespace BarberShop.Domain.Models;

public class Appointment
{
    public int Id { get; set; }
    public Worker Worker { get; set; }
    public int WorkerId { get; set; }
    public Customer Customer { get; set; }
    public int CustomerId { get; set; }
    public Service Service { get; set; }
    public int ServiceId { get; set; }
    public DateTime ScheduledFor { get; set; }

    /// <summary>
    /// What this booking is worth, copied from the service when the booking is
    /// made, and not read from the service again.
    ///
    /// Revenue used to be summed from Service.Price — the price as it is
    /// *today* — so raising the price of a haircut rewrote every haircut ever
    /// completed, and last quarter's figures moved. Reports are history, and
    /// history does not change because a price list did.
    ///
    /// Re-snapshotted only if the booking is moved to a different service,
    /// since it is then a different thing being sold.
    /// </summary>
    public decimal ServicePrice { get; set; }
    public Status Status { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string ExtraDetails { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUpdatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Shared by every occurrence of a recurring booking; null for one-off appointments.</summary>
    public Guid? RecurrenceId { get; set; }

    // Set once each reminder email goes out, so the background sweep never
    // sends the same reminder twice.
    public DateTime? Reminder24hSentAt { get; set; }
    public DateTime? Reminder1hSentAt { get; set; }

}
