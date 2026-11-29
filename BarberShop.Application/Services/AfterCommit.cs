using BarberShop.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace BarberShop.Application.Services;

/// <summary>
/// The cache invalidation and change events that follow a write which has
/// already been committed, done without letting Redis or SignalR report that
/// write as failed.
///
/// By the time these run the data is saved. A Redis outage used to escape
/// from here as a 500, so the client was told a booking, an edit or a
/// cancellation had failed when it had in fact happened — and the retry it
/// was invited to make then booked twice, or was refused as a conflict with
/// itself. A list left stale corrects itself when its entry expires, and an
/// open page that misses an event when it next reloads; a false failure does
/// neither. Each step is attempted even if an earlier one throws, so one
/// unreachable prefix does not leave the others stale as well.
/// </summary>
internal static class AfterCommit
{
    public static async Task InvalidateAsync(
        IRedisService redis, ILogger logger, IEnumerable<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            try
            {
                await redis.InvalidateByPrefixAsync(prefix);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Could not invalidate the cache under {Prefix} after a committed write; it stays stale until it expires",
                    prefix);
            }
        }
    }

    public static async Task NotifyAsync(
        INotificationPublisher notifications, ILogger logger,
        IEnumerable<(string Channel, string EventName)> events)
    {
        foreach (var (channel, eventName) in events)
        {
            try
            {
                await notifications.PublishAsync(channel, eventName);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Could not publish {EventName} on {Channel} after a committed write; open pages refresh on their next load",
                    eventName, channel);
            }
        }
    }
}
