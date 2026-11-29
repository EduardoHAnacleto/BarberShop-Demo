using BarberShop.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace BarberShop.Application.Services;

public class SecurityStampService : ISecurityStampService
{
    // Short TTL keeps the per-request check on Redis instead of SQL Server
    // while capping how long a stale cached stamp can outlive a rotation
    // (relevant only if the explicit cache invalidation is missed).
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly IUnitOfWork _uow;
    private readonly IRedisService _redis;
    private readonly ILogger<SecurityStampService> _logger;

    public SecurityStampService(
        IUnitOfWork uow,
        IRedisService redis,
        ILogger<SecurityStampService> logger)
    {
        _uow = uow;
        _redis = redis;
        _logger = logger;
    }

    // One cache prefix per user, so a rotation invalidates that user's entry
    // and nobody else's. The trailing ':' keeps user 5's prefix from also
    // being the start of user 50's keys.
    private static string CachePrefix(int userId) => $"users:stamp:{userId}:";

    // Versioned, the same way BaseService.GetCachedAsync versions the lists.
    //
    // With a plain key (read the cache, else read the database and store) a
    // check could read the user's stamp from the database just before a
    // logout or password change rotated it, and store it just after the
    // rotation had removed the cached one. The old stamp was then the cached
    // answer for the rest of the TTL, and the token the user had just revoked
    // kept working for up to a minute.
    //
    // So the version is read before the database, and the stamp is stored
    // under a key that includes it. A rotation bumps the version after its
    // commit (InvalidateCacheAsync), so a check that read the old stamp
    // stores it under a key no later check reads, and the next check misses
    // and reads the new stamp.
    public async Task<bool> ValidateAsync(int userId, string? stamp)
    {
        // Tokens issued before stamp support (or tampered ones) carry no
        // stamp claim — always reject so they cannot outlive a rotation.
        if (string.IsNullOrEmpty(stamp))
            return false;

        var prefix = CachePrefix(userId);
        var version = await _redis.GetPrefixVersionAsync(prefix);
        var cacheKey = $"{prefix}v{version}";

        var current = await _redis.GetAsync<string>(cacheKey);

        if (current == null)
        {
            var user = await _uow.Users.GetByIdAsync(userId);
            if (user == null || !user.IsActive)
                return false;

            current = user.SecurityStamp;
            await _redis.SetAsync(cacheKey, current, CacheTtl);
        }

        var valid = string.Equals(current, stamp, StringComparison.Ordinal);

        if (!valid)
            _logger.LogInformation(
                "Rejected revoked token for user {UserId} (stamp mismatch)", userId);

        return valid;
    }

    // Call after the rotation is committed, never before: a check that read
    // the version after a bump made ahead of the commit could still read the
    // old stamp, and store it under the new version.
    //
    // Best-effort, like every step after a commit (see AfterCommit): the new
    // stamp is saved, so a Redis outage here is logged rather than turning a
    // logout or a password change that happened into a 500. What it costs is
    // bounded: a stamp cached before the outage is served until it expires,
    // at most CacheTtl, and while Redis is down no token passes the check at
    // all.
    public Task InvalidateCacheAsync(int userId)
        => AfterCommit.InvalidateAsync(_redis, _logger, [CachePrefix(userId)]);
}
