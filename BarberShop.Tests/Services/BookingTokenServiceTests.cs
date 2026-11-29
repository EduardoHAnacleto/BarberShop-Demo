using BarberShop.Application.Services;
using BarberShop.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace BarberShop.Tests.Services;

/// <summary>
/// The booking token is the only thing that lets an anonymous /book visitor
/// book for a customer, so it must be accepted for the customer it was
/// issued for, for two hours, and for nothing else: not after it expires,
/// not for another customer's id, and not once any part of it has been
/// changed.
/// </summary>
public class BookingTokenServiceTests
{
    private const int CustomerId = 42;

    private readonly ManualTimeProvider _time = new();
    private readonly BookingTokenService _sut;

    public BookingTokenServiceTests()
    {
        _sut = TestBookingTokens.Create(_time);
    }

    // The three fields of a token, to rebuild it with one of them changed.
    private static string[] Fields(string token) => token.Split('.');

    // =========================
    // ISSUE AND ACCEPT
    // =========================

    [Fact]
    public void Issue_GivesATokenThatIsValidForThatCustomer()
    {
        var token = _sut.Issue(CustomerId);

        _sut.IsValidFor(token, CustomerId).Should().BeTrue();
    }

    [Fact]
    public void Issue_GivesTheCustomerIdTheExpiryAndAUrlSafeSignature()
    {
        var token = _sut.Issue(CustomerId);

        var fields = Fields(token);
        fields.Should().HaveCount(3);
        fields[0].Should().Be("42");
        long.Parse(fields[1]).Should().Be(_time.UtcNow.AddHours(2).ToUnixTimeSeconds());
        // base64url: nothing a URL or a JSON string has to escape.
        fields[2].Should().MatchRegex("^[A-Za-z0-9_-]+$");
    }

    [Fact]
    public void IsValidFor_AnotherServiceWithTheSameKey_AcceptsTheToken()
    {
        // Nothing is stored: any instance with the key can check a token,
        // so it survives a restart and works across containers.
        var token = _sut.Issue(CustomerId);

        TestBookingTokens.Create(_time).IsValidFor(token, CustomerId).Should().BeTrue();
    }

    // =========================
    // EXPIRY
    // =========================

    [Fact]
    public void IsValidFor_JustBeforeTwoHours_IsTrue()
    {
        var token = _sut.Issue(CustomerId);

        _time.Advance(TimeSpan.FromHours(2) - TimeSpan.FromSeconds(1));

        _sut.IsValidFor(token, CustomerId).Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(60 * 24)]
    public void IsValidFor_OnceTwoHoursHavePassed_IsFalse(int minutesPastExpiry)
    {
        var token = _sut.Issue(CustomerId);

        _time.Advance(TimeSpan.FromHours(2) + TimeSpan.FromMinutes(minutesPastExpiry));

        _sut.IsValidFor(token, CustomerId).Should().BeFalse();
    }

    // =========================
    // ANOTHER CUSTOMER
    // =========================

    [Fact]
    public void IsValidFor_AnotherCustomersId_IsFalse()
    {
        // The token for the customer this visit created does not book for
        // anyone else's id — which is the whole point of it.
        var token = _sut.Issue(CustomerId);

        _sut.IsValidFor(token, CustomerId + 1).Should().BeFalse();
    }

    // =========================
    // TAMPERING
    // =========================

    [Fact]
    public void IsValidFor_WithTheCustomerIdRewritten_IsFalse()
    {
        // Take a token for your own new customer, put someone else's id in
        // it, and ask for theirs.
        var fields = Fields(_sut.Issue(CustomerId));
        var forged = $"7.{fields[1]}.{fields[2]}";

        _sut.IsValidFor(forged, 7).Should().BeFalse();
    }

    [Fact]
    public void IsValidFor_WithTheExpiryPushedBack_IsFalse()
    {
        var fields = Fields(_sut.Issue(CustomerId));
        var extended = long.Parse(fields[1]) + 86_400;
        var forged = $"{fields[0]}.{extended}.{fields[2]}";

        _time.Advance(TimeSpan.FromHours(3));

        _sut.IsValidFor(forged, CustomerId).Should().BeFalse();
    }

    [Fact]
    public void IsValidFor_WithTheSignatureChanged_IsFalse()
    {
        var fields = Fields(_sut.Issue(CustomerId));
        var signature = Base64Url.DecodeFromChars(fields[2]);
        signature[0] ^= 0x01;
        var forged = $"{fields[0]}.{fields[1]}.{Base64Url.EncodeToString(signature)}";

        _sut.IsValidFor(forged, CustomerId).Should().BeFalse();
    }

    [Fact]
    public void IsValidFor_WithTheSignatureCutShort_IsFalse()
    {
        var fields = Fields(_sut.Issue(CustomerId));
        var forged = $"{fields[0]}.{fields[1]}.{fields[2][..10]}";

        _sut.IsValidFor(forged, CustomerId).Should().BeFalse();
    }

    [Fact]
    public void IsValidFor_TheSameIdSpelledWithALeadingZero_IsFalse()
    {
        // Checked over the text as it arrived, so a token has one spelling.
        var fields = Fields(_sut.Issue(CustomerId));
        var forged = $"0{fields[0]}.{fields[1]}.{fields[2]}";

        _sut.IsValidFor(forged, CustomerId).Should().BeFalse();
    }

    [Fact]
    public void IsValidFor_ATokenSignedWithAnotherKey_IsFalse()
    {
        var other = TestBookingTokens.Create(_time, bookingKey: "a-different-booking-key-of-32-characters-or-more");

        _sut.IsValidFor(other.Issue(CustomerId), CustomerId).Should().BeFalse();
    }

    [Fact]
    public void IsValidFor_ATokenSignedWithTheJwtKeyAsItIs_IsFalse()
    {
        // The HMAC key is derived from the secret for this purpose alone, so
        // a value signed with the JWT key itself is not a booking token.
        var payload = $"{CustomerId}.{_time.UtcNow.AddHours(2).ToUnixTimeSeconds()}";
        var signature = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(TestBookingTokens.JwtKey), Encoding.UTF8.GetBytes(payload));
        var forged = $"{payload}.{Base64Url.EncodeToString(signature)}";

        _sut.IsValidFor(forged, CustomerId).Should().BeFalse();
    }

    // =========================
    // MALFORMED
    // =========================

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("42.1780000000")]
    [InlineData("42.1780000000.c2ln.extra")]
    [InlineData("x.1780000000.c2ln")]
    [InlineData("42.y.c2ln")]
    [InlineData("-42.1780000000.c2ln")]
    [InlineData("+42.1780000000.c2ln")]
    [InlineData(" 42.1780000000.c2ln")]
    [InlineData("42.1780000000.!!!not-base64url!!!")]
    [InlineData("99999999999.1780000000.c2ln")]
    [InlineData("..")]
    public void IsValidFor_SomethingThatIsNotAToken_IsFalse(string? token)
    {
        _sut.IsValidFor(token, CustomerId).Should().BeFalse();
    }

    [Fact]
    public void IsValidFor_AnOverlongToken_IsFalse()
    {
        var token = _sut.Issue(CustomerId) + new string('A', 200);

        _sut.IsValidFor(token, CustomerId).Should().BeFalse();
    }

    // =========================
    // CONFIGURATION
    // =========================

    private static BookingTokenService WithConfig(Dictionary<string, string?> settings, TimeProvider time) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), time);

    [Fact]
    public void Constructor_WithOnlyTheJwtKey_SignsWithIt()
    {
        var onlyJwt = WithConfig(new() { ["Jwt:Key"] = TestBookingTokens.JwtKey }, _time);

        onlyJwt.IsValidFor(_sut.Issue(CustomerId), CustomerId).Should().BeTrue();
    }

    [Fact]
    public void Constructor_WithABookingKey_SignsWithThatAndNotTheJwtKey()
    {
        const string bookingKey = "a-dedicated-booking-key-of-32-characters-or-more";
        var dedicated = WithConfig(new()
        {
            ["Jwt:Key"] = TestBookingTokens.JwtKey,
            ["Booking:TokenKey"] = bookingKey,
        }, _time);
        var sameBookingKey = WithConfig(new() { ["Booking:TokenKey"] = bookingKey }, _time);

        var token = dedicated.Issue(CustomerId);

        sameBookingKey.IsValidFor(token, CustomerId).Should().BeTrue();
        _sut.IsValidFor(token, CustomerId).Should().BeFalse("the JWT key alone must not verify it");
    }

    [Fact]
    public void Constructor_WithNoKeyAtAll_Throws()
    {
        var act = () => WithConfig([], _time);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Booking:TokenKey*Jwt:Key*");
    }

    [Theory]
    [InlineData("Booking:TokenKey")]
    [InlineData("Jwt:Key")]
    public void Constructor_WithAShortKey_ThrowsNamingTheSetting(string setting)
    {
        var act = () => WithConfig(new() { [setting] = "too-short" }, _time);

        act.Should().Throw<InvalidOperationException>().WithMessage($"{setting}*32*");
    }
}
