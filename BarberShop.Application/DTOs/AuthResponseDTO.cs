namespace BarberShop.Application.DTOs;

public class AuthResponseDTO
{
    public string Token { get; set; } = null!;
    public string Email { get; set; } = null!;
    /// <summary>
    /// Role name ("Admin" / "User" / "Client"), not the numeric enum value.
    ///
    /// This is deliberately inconsistent with UserResponseDTO.UserRole, which
    /// serialises as a number, and the difference is easy to trip over. It is
    /// kept as a string because the JWT's role claim is also written with
    /// ToString(), so the login response and the token agree — which is what
    /// the frontend compares against. Changing one without the other would
    /// break authorisation checks silently.
    /// </summary>
    public string UserRole { get; set; } = null!;
}
