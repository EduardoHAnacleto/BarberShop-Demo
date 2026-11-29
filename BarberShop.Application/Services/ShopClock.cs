using BarberShop.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace BarberShop.Application.Services;

public class ShopClock : IShopClock
{
    private readonly TimeZoneInfo _zone;

    public ShopClock(IConfiguration config, ILogger<ShopClock> logger)
    {
        // Shop:TimeZone accepts an IANA id (e.g. "Pacific/Auckland") or a
        // Windows id. When unset, the host's local zone is used — correct for
        // single-machine dev, and containers should set it explicitly.
        var id = config["Shop:TimeZone"];

        if (string.IsNullOrWhiteSpace(id))
        {
            _zone = TimeZoneInfo.Local;

            // Silently standing in UTC for shop wall-clock time is not a
            // harmless default: the same-day lead time in AvailabilityService
            // is then computed against the wrong "now", and the booking grid
            // keeps offering slots that have already passed. In a container
            // TimeZoneInfo.Local is UTC, so this warning is the only signal a
            // white-label deployment gets that Shop__TimeZone was forgotten.
            logger.LogWarning(
                "Shop:TimeZone is not configured; falling back to the host zone {Zone} " +
                "(UTC offset {Offset}). Set Shop__TimeZone to the shop's IANA zone id — " +
                "past time slots stay bookable while this is wrong.",
                _zone.Id,
                _zone.GetUtcOffset(DateTime.UtcNow));

            return;
        }

        try
        {
            _zone = TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            // Starting with a wrong clock is worse than not starting: every
            // availability result would be quietly shifted. Fail loudly, and
            // name the setting so the fix is obvious from the crash log.
            throw new InvalidOperationException(
                $"Shop:TimeZone is set to '{id}', which is not a time zone this host knows. " +
                "Use an IANA id such as 'Pacific/Auckland' or 'America/Sao_Paulo'.", ex);
        }
    }

    public DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _zone);
}
