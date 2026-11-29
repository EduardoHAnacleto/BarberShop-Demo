namespace BarberShop.Application.Interfaces;

/// <summary>
/// A short-lived, signed proof that the caller created a customer record in
/// this visit. POST /api/customers hands one to every caller who is not
/// staff, and the booking endpoints, which are anonymous, accept it in place
/// of a signed-in account: the public /book flow creates the customer and
/// then books for it, and with the token it can book for that customer and
/// for no other. See AppointmentAccessService.CanBookForCustomerAsync.
/// </summary>
public interface IBookingTokenService
{
    /// <summary>A token for <paramref name="customerId"/>, valid for two hours.</summary>
    string Issue(int customerId);

    /// <summary>
    /// True only for a token this server issued for
    /// <paramref name="customerId"/> that has not yet expired. Anything else
    /// — missing, malformed, tampered with, issued for another customer,
    /// expired — is false.
    /// </summary>
    bool IsValidFor(string? token, int customerId);
}
