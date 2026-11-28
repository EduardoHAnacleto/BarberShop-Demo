using System.Security.Cryptography;
using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BarberShop.API.Demo;

// Everything the Portfolio environment (ASPNETCORE_ENVIRONMENT=Portfolio)
// changes, in one place. Program.cs calls into here only when
// IsPortfolio() is true, so Development/Production keep their behavior.
public static class PortfolioDemoExtensions
{
    public const string EnvironmentName = "Portfolio";

    private static bool _jwtKeyGenerated;

    public static bool IsPortfolio(this IHostEnvironment environment)
        => environment.IsEnvironment(EnvironmentName);

    // Must run before AddSwaggerWithJwt / TokenService read Jwt:Key.
    public static void AddPortfolioDemoConfiguration(this WebApplicationBuilder builder)
    {
        var key = builder.Configuration["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
            });
            _jwtKeyGenerated = true;
        }
    }

    // Cors:AllowedOrigins may be a JSON array or one comma-separated value
    // (handy as a single env var: Cors__AllowedOrigins=https://a,https://b).
    public static string[] ResolvePortfolioCorsOrigins(IConfiguration configuration)
    {
        var section = configuration.GetSection("Cors:AllowedOrigins");
        var origins = section.Get<string[]>()
            ?? section.Value?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return origins is { Length: > 0 }
            ? origins
            :
            [
                "http://localhost:3000", "http://127.0.0.1:3000",
                "http://localhost:3001", "http://127.0.0.1:3001",
                // PortfolioHub, which embeds the demo.
                "http://localhost:3010", "http://127.0.0.1:3010",
            ];
    }

    // Behind Cloudflare Tunnel the request reaches the API from cloudflared on
    // the docker network. Trusting the private ranges makes X-Forwarded-For /
    // -Proto effective, so RemoteIpAddress is the visitor (per-visitor auth
    // rate limit instead of one bucket for everybody) and the scheme is https.
    // ForwardLimit stays 1: only the hop added by the trusted proxy counts.
    public static void TrustPrivateNetworkProxies(ForwardedHeadersOptions options)
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("10.0.0.0/8"));
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("172.16.0.0/12"));
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("192.168.0.0/16"));
    }

    public static void AddPortfolioDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DemoOptions>(configuration.GetSection(DemoOptions.Section));
        services.AddSingleton<DemoDatabase>();
        services.AddDbContext<AppDbContext>((sp, options) =>
            sp.GetRequiredService<DemoDatabase>().Configure(options));
        services.AddHostedService<DemoResetBackgroundService>();
    }

    // Registered after the regular DI block: the last registration wins.
    public static void AddPortfolioDemoServices(this IServiceCollection services)
    {
        services.AddScoped<IEmailService, DemoEmailService>();

        // Decorate the real services (resolved by concrete type).
        services.AddScoped<AuthService>();
        services.AddScoped<IAuthService>(sp => new DemoAuthServiceGuard(
            sp.GetRequiredService<AuthService>(),
            sp.GetRequiredService<IUnitOfWork>(),
            sp.GetRequiredService<ILogger<DemoAuthServiceGuard>>()));
        services.AddScoped<UsersService>();
        services.AddScoped<IUsersService>(sp => new DemoUsersServiceGuard(
            sp.GetRequiredService<UsersService>(),
            sp.GetRequiredService<IUnitOfWork>()));

        // SignalR WebSocket/SSE transports carry the JWT in the query string.
        services.PostConfigure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme, DemoSignalRAuth.UseQueryStringTokenForHubs);

        services.PostConfigure<SwaggerGenOptions>(options =>
        {
            if (options.SwaggerGeneratorOptions.SwaggerDocs.TryGetValue("v1", out var info))
                info.Description = SwaggerDescription();
        });
    }

    public static async Task InitializePortfolioDemoAsync(this WebApplication app)
    {
        if (_jwtKeyGenerated)
        {
            app.Logger.LogWarning(
                "Jwt:Key is not configured — using a random signing key generated for this process. " +
                "Sessions end when the container restarts; set Jwt__Key to keep them.");
        }

        await app.Services.GetRequiredService<DemoDatabase>().ResetAsync();

        // Lets the frontend (or PortfolioHub) show the demo logins and when
        // the data will be wiped next.
        app.MapGet("/api/demo", (DemoDatabase database) => new
            {
                mode = EnvironmentName,
                database = "EF Core InMemory",
                resetIntervalHours = database.ResetInterval?.TotalHours,
                lastResetUtc = database.LastResetUtc,
                nextResetUtc = database.NextResetUtc,
                accounts = DemoAccounts.All.Select(a => new
                {
                    email = a.Email,
                    password = a.Password,
                    role = a.Role.ToString(),
                    description = a.Description,
                }),
            })
            .AllowAnonymous()
            .WithTags("Demo");
    }

    private static string SwaggerDescription()
        => "Appointment management system for barber shops — **Portfolio demo**.\n\n" +
           "Data lives in an in-memory database that is rebuilt on a schedule " +
           "(see `GET /api/demo`), so feel free to create, edit and delete.\n\n" +
           "**Demo logins** (shared — they can't be changed or deleted):\n\n" +
           string.Join("\n", DemoAccounts.All.Select(a =>
               $"- {a.Description}: `{a.Email}` / `{a.Password}`")) +
           "\n\n1. Call `POST /api/auth/login` with one of the logins above.\n" +
           "2. Copy the `token` field from the response.\n" +
           "3. Click **Authorize** and paste the token.";
}
