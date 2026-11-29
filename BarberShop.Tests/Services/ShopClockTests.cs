using BarberShop.Application.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace BarberShop.Tests.Services;

/// <summary>
/// These cover the gap that let past time slots stay bookable in production.
///
/// AvailabilityService already had GetAvailability_Today_ExcludesSlotsWithinLeadTime,
/// and it passed — because it mocks IShopClock. The defect was never in the
/// slot arithmetic: the deployed container had no Shop:TimeZone, so the real
/// ShopClock fell back to TimeZoneInfo.Local (UTC in Docker) and reported a
/// "now" thirteen hours behind shop wall-clock time. Every same-day cutoff was
/// computed against that wrong instant. A test that substitutes the clock can
/// never catch a miswired clock, so these exercise the real one.
/// </summary>
public class ShopClockTests
{
    private static IConfiguration Config(string? timeZone) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(timeZone is null
                ? []
                : new Dictionary<string, string?> { ["Shop:TimeZone"] = timeZone })
            .Build();

    private static ShopClock Build(string? timeZone) =>
        new(Config(timeZone), NullLogger<ShopClock>.Instance);

    [Fact]
    public void Now_UsesConfiguredZone_NotTheHostZone()
    {
        var clock = Build("Pacific/Auckland");

        var expected = TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Pacific/Auckland"));

        clock.Now.Should().BeCloseTo(expected, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Now_DiffersFromUtc_WhenTheShopZoneIsOffset()
    {
        // The production symptom in miniature: a UTC clock and an Auckland
        // clock disagree by enough to move the same-day booking cutoff across
        // the whole working day.
        var auckland = Build("Pacific/Auckland");
        var utc = Build("UTC");

        var gap = auckland.Now - utc.Now;

        gap.Should().BeGreaterThan(TimeSpan.FromHours(11));
    }

    [Theory]
    [InlineData("Pacific/Auckland")]
    [InlineData("America/Sao_Paulo")]
    [InlineData("UTC")]
    public void Now_ResolvesTheIanaIdsDeploymentsActuallyUse(string zoneId)
    {
        // tzdata ships in the aspnet base image, so IANA ids must resolve.
        // A white-label client configuring its own city must not crash the API.
        var act = () => Build(zoneId).Now;

        act.Should().NotThrow();
    }

    [Fact]
    public void Constructor_WithUnknownZone_FailsLoudlyAndNamesTheSetting()
    {
        var act = () => Build("Mars/Olympus_Mons");

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Shop:TimeZone*")
            .WithMessage("*Mars/Olympus_Mons*");
    }

    [Fact]
    public void Constructor_WithNoZoneConfigured_FallsBackToHostLocal()
    {
        // Documented dev behaviour, kept deliberately: on a developer machine
        // the host zone is the shop zone. It is only wrong in a container,
        // which is why the fallback now logs a warning.
        var clock = Build(null);

        var expected = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.Local);

        clock.Now.Should().BeCloseTo(expected, TimeSpan.FromSeconds(5));
    }
}
