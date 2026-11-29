namespace BarberShop.Application.DTOs;

/// <summary>
/// A worker as anyone but an admin sees them: enough to choose a barber and
/// book, and nothing else.
///
/// The worker reads are anonymous, because the landing page and the booking
/// flow list the barbers before anyone has signed in. They used to answer
/// with WorkerDTO itself, so anyone on the internet could download every
/// barber's email, phone number, home address, date of birth and hourly wage.
/// A type of its own rather than WorkerDTO with those fields blanked: a field
/// added to WorkerDTO later stays private until someone decides to list it
/// here, instead of being published by default.
/// </summary>
public class PublicWorkerDTO
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Position { get; set; } = string.Empty;
    public List<ServiceDTO> ProvidedServices { get; set; } = new();

    /// <summary>
    /// Empty on every read, as in WorkerDTO (see the frontend's Worker type),
    /// and kept only so this has the shape the pages already expect.
    /// </summary>
    public List<int> ServicesId { get; set; } = new();

    public static PublicWorkerDTO From(WorkerDTO worker) => new()
    {
        Id = worker.Id,
        Name = worker.Name,
        Position = worker.Position,
        ProvidedServices = worker.ProvidedServices.ToList(),
        ServicesId = [],
    };
}
