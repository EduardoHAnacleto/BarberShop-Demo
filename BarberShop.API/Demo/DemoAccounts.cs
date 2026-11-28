using BarberShop.Domain.Enums;

namespace BarberShop.API.Demo;

// The shared logins of the public Portfolio demo. They are intentionally
// published (README, Swagger description, GET /api/demo) — the demo database
// is in-memory and rebuilt on a schedule, so there is nothing to protect
// beyond keeping these accounts usable for the next visitor.
public static class DemoAccounts
{
    public static readonly DemoAccount Admin = new(
        "admin@barbershop.com", "Admin@123", UserRoles.Admin, "Shop owner — admin dashboard");

    public static readonly DemoAccount Barber = new(
        "carlos@barbershop.com", "Worker@123", UserRoles.User, "Barber — worker portal (Carlos Silva)");

    public static readonly DemoAccount Client = new(
        "client@barbershop.com", "Client@123", UserRoles.Client, "Customer — client portal (Jordan Lee)");

    public static IReadOnlyList<DemoAccount> All { get; } = [Admin, Barber, Client];

    public static bool IsDemoAccount(string? email)
        => !string.IsNullOrWhiteSpace(email)
           && All.Any(a => string.Equals(a.Email, email.Trim(), StringComparison.OrdinalIgnoreCase));
}

public sealed record DemoAccount(string Email, string Password, UserRoles Role, string Description);
