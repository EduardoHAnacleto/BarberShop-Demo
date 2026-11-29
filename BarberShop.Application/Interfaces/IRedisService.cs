namespace BarberShop.Application.Interfaces;

public interface IRedisService
{
    Task<T?> GetAsync<T>(string key);
    Task SetAsync<T>(string key, T value, TimeSpan? expiry = null);
    Task RemoveAsync(string key);

    /// <summary>
    /// Makes everything cached under <paramref name="prefix"/> unreachable:
    /// bumps the prefix's version first, then deletes the keys that start
    /// with it to free the memory.
    /// </summary>
    Task InvalidateByPrefixAsync(string prefix);

    /// <summary>
    /// The prefix's cache version: 0 until its first invalidation, one more
    /// after each. BaseService.GetCachedAsync puts it into the key it reads
    /// and writes, so data loaded before an invalidation is never served
    /// after it.
    /// </summary>
    Task<long> GetPrefixVersionAsync(string prefix);
}
