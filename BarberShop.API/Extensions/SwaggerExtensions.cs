using BarberShop.Application.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerUI;
using System.Security.Claims;
using System.Text;

namespace BarberShop.API.Extensions;

public static class SwaggerExtensions
{
    /// <summary>
    /// Hub routes that may carry the JWT in the query string, because their
    /// transports cannot send headers. Must mirror the app.MapHub calls in
    /// Program.cs: a hub added there and forgotten here authenticates on
    /// negotiate and then fails its WebSocket/SSE upgrade with a 403.
    /// </summary>
    private static readonly string[] HubPaths =
    [
        "/workersHub",
        "/servicesHub",
        "/customersHub",
        "/appointmentsHub",
        "/usersHub",
        "/reviewsHub",
        "/scheduleHub",
        "/workerSchedulesHub",
    ];

    private static bool IsHubPath(PathString path) =>
        HubPaths.Any(hub => path.StartsWithSegments(hub, StringComparison.OrdinalIgnoreCase));

    public static IServiceCollection AddSwaggerWithJwt(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // ── JWT Authentication ─────────────────────────────────────────────
        var jwt = configuration.GetSection("Jwt");

        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwt["Issuer"],
                    ValidAudience = jwt["Audience"],
                    IssuerSigningKey = new SymmetricSecurityKey(
                        Encoding.UTF8.GetBytes(jwt["Key"]!))
                };

                // Tokens are long-lived; real session lifetime is enforced here.
                // Every authenticated request checks the token's "stamp" claim
                // against the user's current SecurityStamp (Redis-cached), so
                // logout / password change / email change / role change /
                // deactivation revoke old tokens.
                options.Events = new JwtBearerEvents
                {
                    // SignalR's WebSocket and Server-Sent Events transports
                    // cannot set request headers — the browser APIs do not
                    // allow it — so the JS client appends the JWT as
                    // ?access_token=<jwt> instead. Negotiate is a plain XHR
                    // and does carry the Authorization header, so without
                    // this the two halves of one connection disagree: the
                    // negotiate is authenticated, the transport that follows
                    // is anonymous, and SignalR rejects the mismatch with 403.
                    //
                    // The visible symptom was not a broken hub. Both
                    // transports failed, the client silently fell back to
                    // long polling (XHR, header intact), and eight hubs each
                    // held a poll open — past the six-connection-per-origin
                    // limit browsers apply to HTTP/1.1. Every later API call
                    // queued behind them and never ran, so admin pages hung
                    // mid-save with no error anywhere.
                    //
                    // Restricted to hub paths on purpose: a token in the
                    // query string can end up in proxy logs, browser history
                    // and Referer headers, so it is accepted only where the
                    // transport leaves no alternative. (nginx already turns
                    // access_log off for these paths for the same reason.)
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];

                        if (!string.IsNullOrEmpty(accessToken) &&
                            IsHubPath(context.HttpContext.Request.Path))
                        {
                            context.Token = accessToken;
                        }

                        return Task.CompletedTask;
                    },

                    OnTokenValidated = async context =>
                    {
                        var principal = context.Principal;

                        var sub = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                            ?? principal?.FindFirst("sub")?.Value;
                        var stamp = principal?.FindFirst("stamp")?.Value;

                        if (!int.TryParse(sub, out var userId))
                        {
                            context.Fail("Token has no valid subject.");
                            return;
                        }

                        var stamps = context.HttpContext.RequestServices
                            .GetRequiredService<ISecurityStampService>();

                        if (!await stamps.ValidateAsync(userId, stamp))
                            context.Fail("Token has been revoked.");
                    }
                };
            });

        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "BarberShop API",
                Version = "v1",
                Description =
                    "Appointment management system for barber shops.\n\n" +
                    "**Admin credentials:** admin@barbershop.com / Admin@123\n\n" +
                    "1. Call `POST /api/auth/login` with the credentials above.\n" +
                    "2. Copy the `token` field from the response.\n" +
                    "3. Click **Authorize** and enter: `Bearer <token>`"
            });

            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "Paste your JWT token here."
            });

            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = []
            });
        });

        return services;
    }

    public static WebApplication UseSwaggerWithJwt(this WebApplication app)
    {
        app.UseSwagger();

        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint("/swagger/v1/swagger.json", "BarberShop API v1");
            options.RoutePrefix = "swagger";
            options.DocExpansion(DocExpansion.None);
            options.DefaultModelsExpandDepth(-1);
        });

        return app;
    }
}
