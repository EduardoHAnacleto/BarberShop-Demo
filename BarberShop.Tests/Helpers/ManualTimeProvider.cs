using BarberShop.Application.Services;
using Microsoft.Extensions.Configuration;

namespace BarberShop.Tests.Helpers;

/// <summary>
/// A TimeProvider whose "now" a test sets and moves, for code that has to
/// be seen on both sides of an expiry.
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 07, 01, 08, 00, 00, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => UtcNow;

    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>A BookingTokenService signing with a test key.</summary>
public static class TestBookingTokens
{
    public const string JwtKey = "unit-test-signing-key-at-least-32-characters-long";

    public static BookingTokenService Create(TimeProvider? time = null, string? bookingKey = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = JwtKey,
                ["Booking:TokenKey"] = bookingKey,
            })
            .Build();

        return new BookingTokenService(config, time ?? new ManualTimeProvider());
    }
}
