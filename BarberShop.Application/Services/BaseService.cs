using BarberShop.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace BarberShop.Application.Services;

public abstract class BaseService
{
    protected readonly IRedisService _redis;
    protected readonly INotificationPublisher _notifications;
    private readonly ILogger _afterCommitLogger;

    protected BaseService(IRedisService redis, INotificationPublisher notifications, ILogger logger)
    {
        _redis = redis;
        _notifications = notifications;
        _afterCommitLogger = logger;
    }

    // Cache-aside, with a version per prefix in every key.
    //
    // Plain cache-aside (read the cache, else load and store) has a race: a
    // reader loads the list from the database, a write commits and
    // invalidates, and then the reader stores the list it loaded before the
    // write. That old list was then served until it expired, ten minutes
    // later, or until the next write — and the SignalR push after every
    // write makes each open admin page refetch at the same moment, which
    // made the race easy to hit: a booking that existed was missing from
    // the list for as long as anyone waited.
    //
    // So the version is read before loading, and the entry is read and
    // stored under a key that includes it. Invalidation bumps the version
    // first (see RedisService.InvalidateByPrefixAsync), so a reader that
    // started before the write stores into a key no one reads any more, and
    // the next reader misses and loads fresh data.
    //
    // The prefix is the key up to its first ':', and it must be the name the
    // writes invalidate: "appointments:all" belongs to "appointments". A
    // write that invalidated a narrower prefix ("appointments:all") would
    // bump a version no reader looks at.
    //
    // A Redis outage fails the version read exactly as it fails GetAsync and
    // SetAsync: none of the three catch, so the request fails as before.
    protected async Task<T?> GetCachedAsync<T>(
        string cacheKey,
        Func<Task<T?>> factory,
        TimeSpan? expiry = null)
    {
        var separator = cacheKey.IndexOf(':');
        var prefix = separator < 0 ? cacheKey : cacheKey[..separator];

        var version = await _redis.GetPrefixVersionAsync(prefix);

        // "appointments:all" at version 3 is "appointments:v3:all". It still
        // starts with the prefix, so invalidation's sweep finds and frees it.
        var versionedKey = $"{prefix}:v{version}{cacheKey[prefix.Length..]}";

        var cached = await _redis.GetAsync<T>(versionedKey);
        if (cached != null)
            return cached;

        var data = await factory();

        if (data != null)
            await _redis.SetAsync(versionedKey, data, expiry ?? TimeSpan.FromMinutes(10));

        return data;
    }

    // The cached lists that show another entity's data, by the prefix whose
    // writes change that data. A write that invalidated only its own prefix
    // left these serving the old values for up to ten minutes: rename a
    // customer, a barber or a service and the appointments list went on
    // showing the old name, with no event to make an open page refetch.
    //
    // Read off the response DTOs. Keep it in step with MappingProfile: a
    // cached DTO that starts carrying another entity's field belongs here.
    //   AppointmentResponseDTO: CustomerName, WorkerName, ServiceName.
    //   ReviewResponseDTO: CustomerName, WorkerName, and ServiceName through
    //     the reviewed appointment (see AppointmentsService.Update for the
    //     one appointment write that changes it).
    //   WorkerDTO: ProvidedServices, every field of each ServiceDTO.
    // The users and customers lists carry only their own columns and ids.
    private static readonly IReadOnlyDictionary<string, string[]> AlsoShownIn =
        new Dictionary<string, string[]>
        {
            ["customers"] = ["appointments", "reviews"],
            ["workers"] = ["appointments", "reviews"],
            ["services"] = ["appointments", "reviews", "workers"],
        };

    // The event each of those prefixes' pages listen for.
    private static readonly IReadOnlyDictionary<string, string> ChangeEventOf =
        new Dictionary<string, string>
        {
            ["appointments"] = "AppointmentsChanged",
            ["reviews"] = "ReviewsChanged",
            ["workers"] = "WorkersChanged",
        };

    // Invalidates cachePrefix and every cached list that shows its data (see
    // AlsoShownIn), then publishes each one's change event so the pages that
    // show them refetch.
    //
    // Runs after the write is committed, so it is best-effort: a Redis or
    // SignalR failure is logged and the request still succeeds, because the
    // data is saved and saying otherwise sends the client to redo a write
    // that already happened. See AfterCommit. It used to let either failure
    // escape as a 500.
    //
    // Every invalidation comes before any publish: the refetch an event sets
    // off must already find the new version. The events are published even
    // when an invalidation failed — the open pages then refetch a list that
    // is still cached, which is no worse than not refetching at all.
    protected async Task InvalidateAndNotifyAsync(string cachePrefix, string eventName)
    {
        var changes = new List<(string Prefix, string EventName)> { (cachePrefix, eventName) };

        if (AlsoShownIn.TryGetValue(cachePrefix, out var shownIn))
            changes.AddRange(shownIn.Select(prefix => (prefix, ChangeEventOf[prefix])));

        await AfterCommit.InvalidateAsync(_redis, _afterCommitLogger, changes.Select(c => c.Prefix));
        await AfterCommit.NotifyAsync(_notifications, _afterCommitLogger, changes);
    }
}
