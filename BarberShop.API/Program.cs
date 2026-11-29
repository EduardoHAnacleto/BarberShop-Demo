using BarberShop.API.Demo;
using BarberShop.API.Extensions;
using BarberShop.API.Filters;
using BarberShop.API.Hubs;
using BarberShop.API.Middleware;
using BarberShop.API.Services;
using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Application.Validators;
using BarberShop.Infrastructure.Data;
using BarberShop.Infrastructure.Services;
using BarberShop.Infrastructure.UnitOfWork;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using System.Reflection;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// Portfolio = the public demo: EF Core InMemory instead of SQL Server, seeded
// demo data that resets on a schedule, no outbound email. See BarberShop.API/Demo.
var isPortfolio = builder.Environment.IsPortfolio();
if (isPortfolio)
{
    builder.AddPortfolioDemoConfiguration();
}

// =========================
// Controllers
// =========================
builder.Services.AddOpenApi();
builder.Services.AddControllers(o =>
    {
        // Runs the FluentValidation validators registered below and answers
        // 400 itself when one fails, so an action is protected whether or not
        // it checks ModelState. See ValidationFilter.
        o.Filters.Add<ValidationFilter>();
    })
    .AddJsonOptions(o =>
        o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

// =========================
// AutoMapper
// =========================
builder.Services.AddAutoMapper(cfg =>
{
    cfg.AddProfile<MappingProfile>();
});

// =========================
// SignalR
// =========================
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = true;
});

// =========================
// Swagger
// =========================
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerWithJwt(builder.Configuration);

// =========================
// Redis
// =========================
var redisConnectionString = builder.Configuration.GetConnectionString("Redis")!;

var redisOptions = ConfigurationOptions.Parse(redisConnectionString);
redisOptions.AbortOnConnectFail = false;

var redisConnection = ConnectionMultiplexer.Connect(redisOptions);

builder.Services.AddSingleton<IConnectionMultiplexer>(redisConnection);
builder.Services.AddSingleton<IRedisService, RedisService>();

// =========================
// Observabilidade
// =========================
builder.Services.AddObservability(builder.Configuration, redisConnection);

// =========================
// CORS
// =========================
// Allowed origins come from configuration (Cors:AllowedOrigins) so production
// domains can be added without a rebuild; the localhost dev origins are the
// fallback when nothing is configured.
var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>();

if (isPortfolio)
{
    allowedOrigins = PortfolioDemoExtensions.ResolvePortfolioCorsOrigins(builder.Configuration);
}
else if (allowedOrigins is null || allowedOrigins.Length == 0)
{
    allowedOrigins =
    [
        "http://localhost:3000",
        "http://localhost:3001",
        "http://127.0.0.1:3000",
        "http://127.0.0.1:3001",
    ];
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendPolicy", policy =>
    {
        // Specific origins with AllowCredentials so the browser will accept
        // SignalR WebSocket upgrades and authenticated XHR. AllowAnyOrigin
        // is incompatible with AllowCredentials per the CORS spec.
        policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

// =========================
// Rate limiting
// =========================
// Protects the auth endpoints from brute-force and from the lockout-DoS where
// an attacker deliberately trips another user's 5-strike lockout. Keyed by
// remote IP with a fixed window. This is a secondary (network-level) guard —
// the primary defense against credential attacks is the per-account lockout
// (UserFailedLoginAttempts/UserLockoutEnd), which this limit does not affect.
// 30/min still blocks rapid-fire abuse while comfortably covering a full
// Playwright E2E run, where every browser project logs in independently from
// the same IP.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("auth", httpContext =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
});

// =========================
// Database
// =========================
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

if (builder.Environment.IsDevelopment())
{
    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseInMemoryDatabase("TestDb"));
}
else if (isPortfolio)
{
    builder.Services.AddPortfolioDatabase(builder.Configuration);
}
else
{
    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseSqlServer(connectionString, sqlOptions =>
        {
            sqlOptions.EnableRetryOnFailure(
                maxRetryCount: 10,
                maxRetryDelay: TimeSpan.FromSeconds(30),
                errorNumbersToAdd: null);
            sqlOptions.CommandTimeout(60);
        }));
        // Default tracking — write flows (e.g. WorkersService.Create attaching
        // existing Services to a new Worker) require tracked entities so EF
        // does not mistake them for new rows and trigger IDENTITY_INSERT.
        // Read-heavy queries should opt into AsNoTracking() explicitly.
}

// =========================
// DI — Serviços
// =========================
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IServicesService, ServicesService>();
builder.Services.AddScoped<IAppointmentsService, AppointmentsService>();
builder.Services.AddScoped<ICustomersService, CustomersService>();
builder.Services.AddScoped<IUsersService, UsersService>();
builder.Services.AddScoped<IWorkersService, WorkersService>();
builder.Services.AddScoped<IWorkingHoursService, WorkingHoursService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<ISecurityStampService, SecurityStampService>();
builder.Services.AddScoped<IAvailabilityService, AvailabilityService>();
builder.Services.AddScoped<IAppointmentAccessService, AppointmentAccessService>();
builder.Services.AddScoped<IReviewsService, ReviewsService>();
builder.Services.AddScoped<ILoyaltyService, LoyaltyService>();
builder.Services.AddScoped<IReportsService, ReportsService>();
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddScoped<IAppointmentReminderService, AppointmentReminderService>();
builder.Services.AddHostedService<AppointmentReminderBackgroundService>();
builder.Services.AddScoped<IWaitlistService, WaitlistService>();
builder.Services.AddScoped<IWorkerScheduleService, WorkerScheduleService>();
builder.Services.AddSingleton<IShopClock, ShopClock>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<IBookingTokenService>(sp => new BookingTokenService(
    sp.GetRequiredService<IConfiguration>(), TimeProvider.System));
builder.Services.AddSingleton<IGoogleTokenValidator, GoogleTokenValidator>();
builder.Services.AddScoped<INotificationPublisher, SignalRNotificationPublisher>();

if (isPortfolio)
{
    builder.Services.AddPortfolioDemoServices();
}

// =========================
// Health Checks
// =========================
var healthChecks = builder.Services.AddHealthChecks()
    .AddRedis(
        redisConnectionString,
        name: "redis",
        tags: ["cache", "infrastructure"]);

if (!builder.Environment.IsDevelopment() && !isPortfolio)
{
    healthChecks.AddSqlServer(
        connectionString!,
        name: "sqlserver",
        tags: ["database", "infrastructure"]);
}

builder.Services.AddMemoryCache();

// Global Exception Handler
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

// FluentValidation — every validator in the Application assembly. Nothing
// calls them directly: ValidationFilter (registered on AddControllers above)
// runs the one matching each action argument and refuses the request with a
// 400 before the action runs.
builder.Services.AddValidatorsFromAssemblyContaining<LoginValidator>();

// =========================
// Pipeline HTTP
// =========================
var app = builder.Build();

// Built now, not on the first booking. ShopClock refuses an unknown
// Shop:TimeZone by throwing from its constructor — on purpose, since a wrong
// clock silently shifts every availability result — but as a lazily created
// singleton it threw on the first request that needed it, and
// GlobalExceptionHandler maps InvalidOperationException to 409. So a typo in
// the zone gave a container that started, passed /health, and answered every
// booking and availability request with "conflicts with the current state".
// Resolving it here turns that into a failed startup whose log names the
// setting.
app.Services.GetRequiredService<IShopClock>();

// Built now for the same reason: a missing or short signing key would
// otherwise surface as a 409 the first time anyone books or enters their
// details, not as a failed startup that names Booking:TokenKey or Jwt:Key.
app.Services.GetRequiredService<IBookingTokenService>();

// Lets the real client address through nginx (and Caddy, on a rented
// instance) so the auth rate limiter and the logs see the visitor, not the
// proxy. Which proxies are trusted, and why the whole chain is read, is in
// ForwardedHeadersSetup.
app.UseForwardedHeaders(ForwardedHeadersSetup.BuildOptions(builder.Configuration));

app.UseHttpsRedirection();
app.UseRouting();
app.UseExceptionHandler();
// Scrape endpoint. It exposes request volumes, latencies and business counters
// and has no authentication of its own, so it must not be reachable from the
// public internet. nginx already restricts /metrics to loopback and private
// ranges; this comment records that the restriction is load-bearing, not
// cosmetic, so removing it there silently makes the data public.
app.MapPrometheusScrapingEndpoint();
app.UseCors("FrontendPolicy");
app.UseStaticFiles();
app.UseRateLimiter();

// Off in production unless asked for. It publishes the whole surface of the
// API — every route, every model, every field — to anyone who finds the URL,
// with no authentication of its own, which is a map for someone probing the
// deployment. Outside production it stays on, because that is where it earns
// its keep. Set Swagger:Enabled=true to put it back on a production box
// deliberately, e.g. to demo the API.
if (builder.Configuration.GetValue("Swagger:Enabled", !builder.Environment.IsProduction()))
{
    app.UseSwaggerWithJwt();
}
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseAuthentication();
app.UseAuthorization();

// =========================
// Health Check Endpoints
// =========================
app.MapHealthChecks("/health");

// The verbose per-dependency report is deliberately public on the portfolio
// demo (default true), but a rented client instance disables it via
// HealthChecks__DetailEnabled=false — it enumerates infrastructure internals
// (sprint12072026license §6). The plain /health above always stays available
// for the container healthcheck.
if (builder.Configuration.GetValue("HealthChecks:DetailEnabled", true))
{
    app.MapHealthChecks("/health/detail", new HealthCheckOptions
    {
        ResponseWriter = async (context, report) =>
        {
            context.Response.ContentType = "application/json";

            var result = new
            {
                status = report.Status.ToString(),
                duration = report.TotalDuration.TotalMilliseconds + "ms",
                checks = report.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    duration = e.Value.Duration.TotalMilliseconds + "ms",
                    tags = e.Value.Tags,
                    description = e.Value.Description,
                    error = e.Value.Exception?.Message
                })
            };

            await context.Response.WriteAsJsonAsync(result);
        }
    });
}

// =========================
// Controllers e Hubs
// =========================
try
{
    app.MapControllers();
}
catch (ReflectionTypeLoadException ex)
{
    foreach (var e in ex.LoaderExceptions)
        Console.WriteLine(e?.Message);
    throw;
}

app.MapHub<WorkersHub>("/workersHub").RequireCors("FrontendPolicy");
app.MapHub<ServicesHub>("/servicesHub").RequireCors("FrontendPolicy");
app.MapHub<CustomersHub>("/customersHub").RequireCors("FrontendPolicy");
app.MapHub<AppointmentsHub>("/appointmentsHub").RequireCors("FrontendPolicy");
app.MapHub<UsersHub>("/usersHub").RequireCors("FrontendPolicy");
app.MapHub<ReviewsHub>("/reviewsHub").RequireCors("FrontendPolicy");
app.MapHub<ScheduleHub>("/scheduleHub").RequireCors("FrontendPolicy");
app.MapHub<WorkerSchedulesHub>("/workerSchedulesHub").RequireCors("FrontendPolicy");

if (isPortfolio)
{
    await app.InitializePortfolioDemoAsync();
}

app.Run();
