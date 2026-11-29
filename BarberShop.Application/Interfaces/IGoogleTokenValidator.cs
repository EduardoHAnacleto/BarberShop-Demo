namespace BarberShop.Application.Interfaces;

/// <summary>
/// Checks a Google ID token and says whose it is.
///
/// A seam around GoogleJsonWebSignature.ValidateAsync, which is static.
/// Called inline from AuthService, it made everything after the token check
/// in GoogleLoginAsync impossible to unit-test, and first-time Google
/// sign-in — which once failed for every new user without anyone noticing —
/// had no test at all.
/// </summary>
public interface IGoogleTokenValidator
{
    /// <summary>
    /// Returns the identity in <paramref name="idToken"/> if Google signed it,
    /// it has not expired, and it was issued for <paramref name="audience"/>
    /// (this app's OAuth client id). Throws otherwise.
    /// </summary>
    Task<GoogleIdentity> ValidateAsync(string idToken, string audience);
}

/// <summary>
/// The parts of a validated Google ID token that sign-in uses. Subject is
/// Google's stable id for the account; the email can change, it cannot.
/// </summary>
public sealed record GoogleIdentity(string Subject, string Email, bool EmailVerified, string? Name);
