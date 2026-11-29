using Microsoft.AspNetCore.HttpOverrides;

namespace BarberShop.API.Extensions;

public static class ForwardedHeadersSetup
{
    /// <summary>
    /// Which proxies may tell the API who the client is, and how far back
    /// along the chain to believe them.
    ///
    /// nginx runs in its own container, so it reaches the API from the Docker
    /// bridge network — not loopback. The middleware trusts loopback and
    /// nothing else by default, and silently DISCARDS X-Forwarded-For from any
    /// other peer: every request then looked like it came from the proxy
    /// itself. That is not cosmetic. The auth rate limiter partitions on
    /// HttpContext.Connection.RemoteIpAddress, so one shared key meant a
    /// single 30-requests-per-minute budget for login, register,
    /// forgot-password and google-login across every client in the world —
    /// and client IPs were missing from the logs.
    ///
    /// Only the private ranges a sidecar proxy can come from are trusted.
    /// Clearing the list instead (as ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
    /// does) would trust every upstream, letting a caller send their own
    /// X-Forwarded-For and walk straight past the rate limit.
    ///
    /// ForwardLimit is lifted (null, so the whole chain is read) because a
    /// rented instance has two proxies, not one: client → Caddy → nginx →
    /// API. Caddy writes the client into X-Forwarded-For and nginx appends
    /// Caddy's own private address after it. The default limit of 1 read only
    /// that last entry, so every visitor resolved to Caddy and the whole
    /// instance shared one rate-limit bucket — one busy minute locked
    /// everyone out of signing in.
    ///
    /// Reading the whole chain is still safe against spoofing. The middleware
    /// walks X-Forwarded-For from the right and stops at the first entry whose
    /// sender is not a known proxy: nginx (private) vouches for Caddy, Caddy
    /// (private) vouches for the client, and the client's public address is
    /// not trusted to vouch for anything. Whatever a caller writes into the
    /// header themselves sits to the left of their own address and is never
    /// reached. Behind Cloudflare, nginx's realip has already put the visitor
    /// in $remote_addr, so the chain ends at the visitor the same way.
    /// </summary>
    public static ForwardedHeadersOptions BuildOptions(IConfiguration configuration)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = null,
        };

        foreach (var cidr in (configuration["ForwardedHeaders:KnownNetworks"]
                ?? "10.0.0.0/8,172.16.0.0/12,192.168.0.0/16")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
        }

        return options;
    }
}
