using BarberShop.Domain.Models;

namespace BarberShop.Application.DTOs;

public class AppointmentRequestDTO
{
    public int Id { get; set; }
    public int WorkerId { get; set; }
    public int CustomerId { get; set; }
    public int ServiceId { get; set; }
    public DateTime ScheduledFor { get; set; }

    // Null when the body leaves it out, and a staff update then keeps the
    // booking's status. It used to be the plain enum, so an omitted status
    // was its default, Scheduled: a PUT that did not mention it put a
    // completed, cancelled or deleted booking back on the calendar — out of
    // the revenue and the loyalty count, its CompletedAt cleared. A create
    // ignores it (a new booking is always Scheduled), and so does a
    // customer's reschedule.
    public Status? Status { get; set; }
    public DateTime? CompletedAt { get; set; }

    // Null when the body leaves it out, and an update then keeps the
    // booking's notes; an empty string clears them. It used to default to an
    // empty string, so any PUT that did not mention the notes wiped them. A
    // create reads null as no notes.
    public string? ExtraDetails { get; set; }

    /// <summary>
    /// The token POST /api/customers returned with the customer this books
    /// for, when the caller is neither staff nor that customer's own user
    /// (see IAppointmentAccessService.CanBookForCustomerAsync). Read only
    /// when booking; an update ignores it.
    /// </summary>
    public string? BookingToken { get; set; }
}
