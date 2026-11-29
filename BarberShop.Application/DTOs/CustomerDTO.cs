using System.Text.Json.Serialization;

namespace BarberShop.Application.DTOs;

public class CustomerDTO
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;

    // An update applies the date of birth only when the body names it, so a
    // body that leaves it out keeps the one on record. It used to default to
    // DateTime.MinValue, which the mapping then wrote over the customer: the
    // client portal's profile form (PUT /api/customers/me) has no date of
    // birth and never sends one, so every profile save wiped it.
    //
    // Named, it is applied even as null, which clears it — null is a real
    // value here (registration stores it for "not given"), so it cannot
    // stand for "unchanged" as well. Hence a flag that records whether the
    // body set it, rather than a nullable that means two things. JSON sets
    // the property only when the member is present.
    public DateTime? DateOfBirth
    {
        get => _dateOfBirth;
        set
        {
            _dateOfBirth = value;
            DateOfBirthGiven = true;
        }
    }
    private DateTime? _dateOfBirth;

    /// <summary>Whether DateOfBirth was set, by the JSON body or by code.</summary>
    [JsonIgnore]
    public bool DateOfBirthGiven { get; private set; }

    public string Email { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
}

/// <summary>
/// What POST /api/customers answers: the new customer, and — for a caller
/// who is not staff — the booking token that lets this visit book for it
/// (IBookingTokenService). Null for staff, who may book for anyone.
///
/// A type of its own rather than a field on CustomerDTO, so the token is in
/// this one response and not in every customer read, and is never bound
/// from a request body.
/// </summary>
public class CreatedCustomerDTO : CustomerDTO
{
    public string? BookingToken { get; set; }

    public static CreatedCustomerDTO From(CustomerDTO customer, string? bookingToken) => new()
    {
        Id = customer.Id,
        Name = customer.Name,
        DateOfBirth = customer.DateOfBirth,
        Email = customer.Email,
        PhoneNumber = customer.PhoneNumber,
        BookingToken = bookingToken,
    };
}
