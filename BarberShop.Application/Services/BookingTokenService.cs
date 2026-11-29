using BarberShop.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BarberShop.Application.Services;

/// <summary>
/// Issues and checks the booking tokens described on IBookingTokenService.
///
/// A token is "{customerId}.{expiresAtUnixSeconds}.{signature}", where the
/// signature is HMAC-SHA256 over the first two fields and is written in
/// base64url, so the whole token is URL-safe and needs no escaping in a JSON
/// body. Nothing is stored on the server: the signature is the proof, and
/// the expiry inside it is what makes the proof run out.
/// </summary>
public class BookingTokenService : IBookingTokenService
{
    // Long enough to fill in the booking form, find the slot taken, and come
    // back with another; short enough that a token copied out of a log or
    // off a shared screen is soon worth nothing.
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);

    // Three short fields come to well under this. Anything longer is not a
    // token of ours, and is refused before any work is spent on it.
    private const int MaxTokenLength = 128;

    // What the signing key is derived for. Changing it invalidates every
    // token issued under the old one, which at two hours is harmless.
    private static readonly byte[] KeyPurpose = Encoding.UTF8.GetBytes("BarberShop booking token v1");

    private readonly byte[] _key;
    private readonly TimeProvider _time;

    /// <summary>
    /// Signs with Booking:TokenKey when it is set, and otherwise with the
    /// JWT signing key, Jwt:Key.
    ///
    /// The fallback is so that no deployment has to add a secret for this:
    /// every one that can sign anyone in already has Jwt:Key. The dedicated
    /// setting is there for a deployment that wants to rotate the two apart
    /// — a new Jwt:Key signs everyone out, a new booking key only voids
    /// tokens that last two hours anyway.
    ///
    /// Either way the secret is not used as it is. The HMAC key is derived
    /// from it with HKDF for this one purpose, so that when the two settings
    /// share a secret, a booking token's signature is still never a value
    /// the JWT key would have produced, and the other way round.
    /// </summary>
    public BookingTokenService(IConfiguration config, TimeProvider time)
    {
        var secret = config["Booking:TokenKey"];
        var setting = "Booking:TokenKey";

        if (string.IsNullOrEmpty(secret))
        {
            secret = config["Jwt:Key"];
            setting = "Jwt:Key";
        }

        if (string.IsNullOrEmpty(secret))
            throw new InvalidOperationException(
                "Neither Booking:TokenKey nor Jwt:Key is configured; booking tokens cannot be signed.");

        // The same floor TokenService puts on Jwt:Key.
        if (secret.Length < 32)
            throw new InvalidOperationException($"{setting} must be at least 32 characters long.");

        _key = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            Encoding.UTF8.GetBytes(secret),
            outputLength: 32,
            info: KeyPurpose);
        _time = time;
    }

    public string Issue(int customerId)
    {
        var expiresAt = _time.GetUtcNow().Add(Lifetime).ToUnixTimeSeconds();
        var payload = string.Create(CultureInfo.InvariantCulture, $"{customerId}.{expiresAt}");

        return $"{payload}.{Base64Url.EncodeToString(Sign(payload))}";
    }

    public bool IsValidFor(string? token, int customerId)
    {
        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
            return false;

        var parts = token.Split('.');
        if (parts.Length != 3)
            return false;

        // Digits only: no sign, no spaces, no thousands separators. And the
        // signature below is checked over the fields as they arrived, not as
        // they parse, so "05" is not a second spelling of a token for 5.
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var tokenCustomerId) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAt))
            return false;

        byte[] signature;
        try
        {
            signature = Base64Url.DecodeFromChars(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }

        // Constant time, so how long a refusal takes says nothing about how
        // many leading bytes of a forged signature were right.
        var expected = Sign($"{parts[0]}.{parts[1]}");
        if (!CryptographicOperations.FixedTimeEquals(signature, expected))
            return false;

        // Only now are the fields trusted, since only now are they known to
        // be ours.
        return tokenCustomerId == customerId
            && _time.GetUtcNow().ToUnixTimeSeconds() < expiresAt;
    }

    private byte[] Sign(string payload) =>
        HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(payload));
}
