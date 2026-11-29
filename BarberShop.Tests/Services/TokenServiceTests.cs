using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using BarberShop.Application.Services;
using BarberShop.Domain.Enums;
using BarberShop.Domain.Models;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace BarberShop.Tests.Services;

/// <summary>
/// Covers the token's own lifetime, which previously had no test at all.
///
/// Every token was issued with a 365-day exp regardless of the caller's
/// "remember me" choice — the flag reached the API and was discarded, while the
/// frontend's own type documented it as producing a 30-day token. Because the
/// SignalR JS client cannot set an Authorization header on the WebSocket
/// transport, it appends the JWT as ?access_token= in the URL, so any proxy or
/// access log in the path captured a credential that stayed valid for a year.
/// </summary>
public class TokenServiceTests
{
    private readonly TokenService _sut;

    public TokenServiceTests()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = "unit-test-signing-key-at-least-32-characters-long",
                ["Jwt:Issuer"] = "barbershop-tests",
                ["Jwt:Audience"] = "barbershop-tests",
            })
            .Build();

        _sut = new TokenService(config);
    }

    private static User NewUser() => new()
    {
        Id = 7,
        Email = "someone@barbershop.com",
        UserRole = UserRoles.Client,
        SecurityStamp = "stamp-value",
    };

    private static JwtSecurityToken Read(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token);

    [Fact]
    public void GenerateToken_WithoutRememberMe_ExpiresWithinTheWorkingDay()
    {
        var token = Read(_sut.GenerateToken(NewUser()));

        token.ValidTo.Should().BeAfter(DateTime.UtcNow);
        token.ValidTo.Should().BeBefore(DateTime.UtcNow.AddHours(13));
    }

    [Fact]
    public void GenerateToken_WithRememberMe_LastsLongerButStillExpires()
    {
        var token = Read(_sut.GenerateToken(NewUser(), rememberMe: true));

        token.ValidTo.Should().BeAfter(DateTime.UtcNow.AddDays(29));
        token.ValidTo.Should().BeBefore(DateTime.UtcNow.AddDays(31));
    }

    [Fact]
    public void GenerateToken_NeverIssuesTheOldYearLongLifetime()
    {
        // The regression guard: a token valid for a year turns any leaked
        // access_token query parameter into a year-long credential.
        foreach (var rememberMe in new[] { true, false })
        {
            Read(_sut.GenerateToken(NewUser(), rememberMe))
                .ValidTo.Should().BeBefore(DateTime.UtcNow.AddDays(60));
        }
    }

    [Fact]
    public void GenerateToken_CarriesTheClaimsAuthorisationDependsOn()
    {
        var token = Read(_sut.GenerateToken(NewUser()));

        token.Claims.Should().Contain(c => c.Type == JwtRegisteredClaimNames.Sub && c.Value == "7");
        token.Claims.Should().Contain(c => c.Type == "stamp" && c.Value == "stamp-value");
        // Role is written with ToString(), which is why AuthResponseDTO.UserRole
        // is a string too — the frontend compares the two.
        token.Claims.Should().Contain(c => c.Type == ClaimTypes.Role && c.Value == "Client");
    }
}
