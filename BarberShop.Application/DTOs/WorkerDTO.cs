using System.Text.Json.Serialization;

namespace BarberShop.Application.DTOs;

public class WorkerDTO
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;

    // Write-only: every read answers it empty and puts the worker's services
    // in ProvidedServices. An update replaces the services only when the body
    // names this list. It used to default to an empty one, so a PUT that left
    // it out took every service away from the barber, who then vanished from
    // the booking page for all of them. Named as an empty list, it still
    // clears them. A flag, as on CustomerDTO.DateOfBirth, rather than a
    // nullable list, so reads keep answering [] and not null.
    public List<int> ServicesId
    {
        get => _servicesId;
        set
        {
            _servicesId = value ?? [];
            ServicesIdGiven = true;
        }
    }
    private List<int> _servicesId = [];

    /// <summary>Whether ServicesId was set, by the JSON body or by code.</summary>
    [JsonIgnore]
    public bool ServicesIdGiven { get; private set; }

    public List<ServiceDTO> ProvidedServices { get; set; } = new ();
    public string PhoneNumber { get; set; } = string.Empty;

    // As on CustomerDTO: applied only when the body names it, and named as
    // null it clears it. It was a plain DateTime, so an omitted date of birth
    // was DateTime.MinValue, and an update that did not send one (the admin
    // form leaves an empty field out) recorded the barber as born in year 1.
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

    public string Address { get; set; } = string.Empty;
    public decimal WagePerHour { get; set; }
    public string Position { get; set; } = string.Empty;
    public string Email { get; set; } = null!;
}
