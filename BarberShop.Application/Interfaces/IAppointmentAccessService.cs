namespace BarberShop.Application.Interfaces;

/// <summary>
/// Resource-level authorization for appointment data. Admins have full access;
/// clients are scoped to their own customer record and workers to their own
/// worker record. Prevents the IDOR where any authenticated user could read or
/// mutate another person's appointments.
/// </summary>
public interface IAppointmentAccessService
{
    Task<bool> CanViewCustomerAsync(int callerUserId, bool isAdmin, int customerId);
    Task<bool> CanViewWorkerAsync(int callerUserId, bool isAdmin, int workerId);
    Task<bool> CanMutateAsync(int callerUserId, bool isAdmin, IEnumerable<int> appointmentIds);

    /// <summary>
    /// Whether the caller may move an appointment through its lifecycle
    /// (scheduled, on-going, completed, no-show). Narrower than
    /// <see cref="CanMutateAsync"/>: only an admin or the worker assigned to
    /// the appointment, never the customer who booked it.
    /// </summary>
    Task<bool> CanChangeStatusAsync(int callerUserId, bool isAdmin, int appointmentId);

    /// <summary>
    /// Whether the caller is staff: an admin, or a user linked to a worker
    /// record. There is no Worker role — a barber signs in as a user whose
    /// record names their worker, which is how CanChangeStatusAsync knows
    /// them too. <paramref name="callerUserId"/> is null for an anonymous
    /// caller.
    /// </summary>
    Task<bool> IsStaffAsync(int? callerUserId, bool isAdmin);

    /// <summary>
    /// Whether the caller may book for <paramref name="customerId"/>. Staff
    /// may book for anyone, and a signed-in user for the customer their own
    /// user record links. Anyone else — another signed-in user, or an
    /// anonymous visitor — needs a booking token for that customer, which
    /// POST /api/customers gave whoever created it (IBookingTokenService).
    /// <paramref name="callerUserId"/> is null for an anonymous caller.
    /// </summary>
    Task<bool> CanBookForCustomerAsync(
        int? callerUserId, bool isAdmin, int customerId, string? bookingToken);
}
