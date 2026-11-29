using BarberShop.Application.Interfaces;
using Google.Apis.Auth;

namespace BarberShop.Application.Services;

/// <summary>
/// The real check, against Google's published signing keys. Stateless, so it
/// is registered as a singleton.
/// </summary>
public sealed class GoogleTokenValidator : IGoogleTokenValidator
{
    public async Task<GoogleIdentity> ValidateAsync(string idToken, string audience)
    {
        var payload = await GoogleJsonWebSignature.ValidateAsync(
            idToken,
            new GoogleJsonWebSignature.ValidationSettings { Audience = new[] { audience } });

        return new GoogleIdentity(payload.Subject, payload.Email, payload.EmailVerified, payload.Name);
    }
}
