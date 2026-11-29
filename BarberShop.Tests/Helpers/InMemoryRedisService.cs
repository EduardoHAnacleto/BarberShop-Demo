using BarberShop.Application.Interfaces;
using System.Collections.Concurrent;
using System.Text.Json;

namespace BarberShop.Tests.Helpers;

/// <summary>
/// IRedisService in memory, behaving like RedisService where the cache
/// tests depend on it: values are stored as JSON, so what comes back is a
/// copy and not the object that was stored; a prefix's version is 0 until
/// it is first invalidated; and InvalidateByPrefixAsync bumps the version
/// before it deletes the keys that start with the prefix. Expiry is
/// ignored — a test finishes well inside any TTL.
/// </summary>
public sealed class InMemoryRedisService : IRedisService
{
    private readonly ConcurrentDictionary<string, string> _values = new();
    private readonly ConcurrentDictionary<string, long> _versions = new();

    public Task<T?> GetAsync<T>(string key) =>
        Task.FromResult(_values.TryGetValue(key, out var json)
            ? JsonSerializer.Deserialize<T>(json)
            : default);

    public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null)
    {
        _values[key] = JsonSerializer.Serialize(value);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key)
    {
        _values.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task InvalidateByPrefixAsync(string prefix)
    {
        _versions.AddOrUpdate(prefix, 1, (_, version) => version + 1);

        foreach (var key in _values.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
            _values.TryRemove(key, out _);

        return Task.CompletedTask;
    }

    public Task<long> GetPrefixVersionAsync(string prefix) =>
        Task.FromResult(_versions.TryGetValue(prefix, out var version) ? version : 0);
}
