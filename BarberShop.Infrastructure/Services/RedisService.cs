using BarberShop.Application.Interfaces;
using StackExchange.Redis;
using System.Text.Json;

namespace BarberShop.Infrastructure.Services;

public class RedisService : IRedisService
{
    private readonly IDatabase _db;
    private readonly IConnectionMultiplexer _redis;

    public RedisService(IConnectionMultiplexer redis)
    {
        _redis = redis;
        _db = redis.GetDatabase();
    }

    // ===============================
    // SET GENERIC
    // ===============================
    public async Task SetAsync<T>(
        string key,
        T value,
        TimeSpan? expiry = null)
    {
        var json = JsonSerializer.Serialize(value);
        await _db.StringSetAsync(key, json, (Expiration)expiry);
    }

    // ===============================
    // GET GENERIC
    // ===============================
    public async Task<T?> GetAsync<T>(string key)
    {
        var value = await _db.StringGetAsync(key);

        if (!value.HasValue)
            return default;

        return JsonSerializer.Deserialize<T>(value.ToString()!);
    }

    // ===============================
    // REMOVE
    // ===============================
    public async Task RemoveAsync(string key)
    {
        await _db.KeyDeleteAsync(key);
    }
    // ===============================
    // PREFIX VERSION
    // ===============================
    // One counter per prefix, with no expiry: the only thing that may change
    // it is InvalidateByPrefixAsync. Kept under its own "cachever:" namespace
    // so the key sweep below never deletes it (no prefix the services
    // invalidate is the start of "cachever:") — a counter that dropped back
    // to 0 could hand out an old entry again. A missing counter reads as 0.
    private static RedisKey VersionKey(string prefix) => $"cachever:{prefix}";

    public async Task<long> GetPrefixVersionAsync(string prefix)
    {
        var value = await _db.StringGetAsync(VersionKey(prefix));

        return value.HasValue ? (long)value : 0;
    }

    // ===============================
    // INVALIDATE BY PREFIX
    // ===============================
    public async Task InvalidateByPrefixAsync(string prefix)
    {
        // The version goes up first, atomically (INCR), and that is what
        // invalidates: from here on every reader looks under new keys.
        // Deleting the old keys alone could not stop a reader that loaded
        // its list just before the write from storing it just after the
        // delete, where it stayed until it expired. The sweep below only
        // frees the memory the old version's entries still hold.
        await _db.StringIncrementAsync(VersionKey(prefix));

        var endpoints = _redis.GetEndPoints();
        var server = _redis.GetServer(endpoints.First());

        var keys = server.Keys(
            pattern: $"{prefix}*"
        );

        foreach (var key in keys)
        {
            await _db.KeyDeleteAsync(key);
        }
    }
}