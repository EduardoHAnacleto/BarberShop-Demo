using BarberShop.Application.Interfaces;
using BarberShop.Infrastructure.Data;
using BarberShop.Infrastructure.Data.InMemory;
using BarberShop.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace BarberShop.API.Demo;

public sealed class DemoOptions
{
    public const string Section = "Demo";

    // Hours between automatic wipes of the demo data. 0 disables the
    // schedule (the data then lives until the container restarts).
    public double ResetIntervalHours { get; set; } = 6;
}

// Owns the Portfolio demo's in-memory database.
//
// Each reset seeds a brand-new, uniquely named InMemory database and only then
// points new DbContexts at it ("blue/green"): requests already running finish
// against the previous generation instead of seeing a half-empty store, and
// the old generation is dropped after a short grace period.
public sealed class DemoDatabase
{
    // Mirrors the ON DELETE CASCADE clauses of database/schema.sql — every
    // other FK there is NO ACTION. See InMemoryIntegrityInterceptor.
    public static IReadOnlyList<(Type Dependent, string ForeignKeyProperty)> DatabaseCascades { get; } =
    [
        (typeof(Review), nameof(Review.AppointmentId)),
        (typeof(Waitlist), nameof(Waitlist.CustomerId)),
        (typeof(WorkerSchedule), nameof(WorkerSchedule.WorkerId)),
    ];

    private static readonly TimeSpan DropGracePeriod = TimeSpan.FromMinutes(2);

    private readonly InMemoryIntegrityInterceptor _integrity = new(DatabaseCascades);
    // Explicit root: the request-scoped contexts (DI) and the seeding
    // contexts created here must see the same stores regardless of which EF
    // internal service provider each one ends up with.
    private readonly InMemoryDatabaseRoot _root = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IServiceProvider _services;
    private readonly IShopClock _clock;
    private readonly ILogger<DemoDatabase> _logger;
    private readonly TimeSpan? _interval;

    private volatile string _currentName = "BarberShopDemo-empty";

    public DemoDatabase(
        IServiceProvider services,
        IShopClock clock,
        Microsoft.Extensions.Options.IOptions<DemoOptions> options,
        ILogger<DemoDatabase> logger)
    {
        _services = services;
        _clock = clock;
        _logger = logger;
        var hours = options.Value.ResetIntervalHours;
        _interval = hours > 0 ? TimeSpan.FromHours(hours) : null;
    }

    public string CurrentName => _currentName;
    public DateTime? LastResetUtc { get; private set; }
    public TimeSpan? ResetInterval => _interval;
    public DateTime? NextResetUtc => LastResetUtc + _interval;

    public void Configure(DbContextOptionsBuilder options)
        => Configure(options, _currentName);

    private void Configure(DbContextOptionsBuilder options, string databaseName)
        => options
            .UseInMemoryDatabase(databaseName, _root)
            .AddInterceptors(_integrity)
            // UnitOfWork.BeginTransactionAsync is a no-op on InMemory; the
            // default (throw) would break the Google sign-up flow.
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));

    public async Task ResetAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var newName = $"BarberShopDemo-{Guid.NewGuid():N}";

            await using (var db = CreateContext(newName))
            {
                await db.Database.EnsureCreatedAsync(ct);
                await DemoDataSeeder.SeedAsync(db, _clock.Now, ct);
            }

            var previous = _currentName;
            _currentName = newName;
            LastResetUtc = DateTime.UtcNow;

            await FlushCacheAsync();
            _logger.LogInformation(
                "Demo database reset — now serving {Database}; next reset {NextReset:u}",
                newName, NextResetUtc);

            _ = DropLaterAsync(previous);
        }
        finally
        {
            _gate.Release();
        }
    }

    private AppDbContext CreateContext(string databaseName)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        Configure(builder, databaseName);
        return new AppDbContext(builder.Options);
    }

    // Cached query results (Redis, 10 min TTL) and security stamps belong to
    // the previous generation — their ids now point at different rows.
    private async Task FlushCacheAsync()
    {
        try
        {
            await _services.GetRequiredService<IRedisService>().InvalidateByPrefixAsync("");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not flush the Redis cache after the demo reset");
        }
    }

    private async Task DropLaterAsync(string databaseName)
    {
        try
        {
            await Task.Delay(DropGracePeriod);
            await using var db = CreateContext(databaseName);
            await db.Database.EnsureDeletedAsync();
            // Anything cached by requests that were still running on the old
            // generation during the grace period.
            await FlushCacheAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not drop old demo database {Database}", databaseName);
        }
    }
}

public sealed class DemoResetBackgroundService(
    DemoDatabase database,
    ILogger<DemoResetBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (database.ResetInterval is not { } interval)
        {
            logger.LogInformation("Demo reset schedule disabled (Demo:ResetIntervalHours <= 0)");
            return;
        }

        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await database.ResetAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Scheduled demo reset failed — keeping the current data");
            }
        }
    }
}
