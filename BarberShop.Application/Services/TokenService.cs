using BarberShop.Domain.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace BarberShop.Application.Services;

public class TokenService
{
    // Session lifetime is primarily governed by the SecurityStamp claim, which
    // is validated on every request and rotated on logout / password change /
    // email change / role change / deactivation — so a stolen token can
    // always be revoked, and a token never outlives the role it claims.
    //
    // The exp is nonetheless a real bound, not a formality. The SignalR JS
    // client cannot set an Authorization header on the WebSocket transport, so
    // it appends the JWT as ?access_token= in the URL, where it can be captured
    // by any proxy or access log in the path. A 365-day exp meant such a
    // capture stayed usable for a year unless someone happened to log out.
    //
    // "Remember me" now selects between the two: unchecked gives a token that
    // expires with the working day, checked gives one that survives restarts.
    private const int DefaultTokenLifetimeHours = 12;
    private const int RememberMeTokenLifetimeDays = 30;

    private readonly SymmetricSecurityKey _key;
    private readonly string _issuer;
    private readonly string _audience;

    public TokenService(IConfiguration config)
    {
        var jwtKey = config["Jwt:Key"]
            ?? throw new InvalidOperationException("Jwt:Key is not configured.");

        if (jwtKey.Length < 32)
            throw new InvalidOperationException("Jwt:Key must be at least 32 characters long.");

        _issuer = config["Jwt:Issuer"]
            ?? throw new InvalidOperationException("Jwt:Issuer is not configured.");

        _audience = config["Jwt:Audience"]
            ?? throw new InvalidOperationException("Jwt:Audience is not configured.");

        _key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
    }

    /// <param name="rememberMe">
    /// When true the token is issued with the longer lifetime. Previously this
    /// flag reached the API and was discarded, so every session lasted a year
    /// regardless — while the frontend's own type documented it as producing a
    /// 30-day token. The comment and the behaviour now agree.
    /// </param>
    public string GenerateToken(User user, bool rememberMe = false)
    {
        var creds = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(ClaimTypes.Role, user.UserRole.ToString()),
            // Revocation token: must match the user's current SecurityStamp,
            // checked in OnTokenValidated on every authenticated request.
            new Claim("stamp", user.SecurityStamp),
        };

        var token = new JwtSecurityToken(
            issuer: _issuer,
            audience: _audience,
            claims: claims,
            expires: rememberMe
                ? DateTime.UtcNow.AddDays(RememberMeTokenLifetimeDays)
                : DateTime.UtcNow.AddHours(DefaultTokenLifetimeHours),
            signingCredentials: creds
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
