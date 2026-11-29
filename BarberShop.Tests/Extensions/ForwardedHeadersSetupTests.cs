using BarberShop.API.Extensions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;

namespace BarberShop.Tests.Extensions;

/// <summary>
/// Runs the real ForwardedHeaders middleware with the options Program.cs
/// builds, because the failure these guard against is configuration, not
/// code: with the default ForwardLimit of 1, a rented instance (client →
/// Caddy → nginx → API) resolved every visitor to Caddy's address and the
/// whole instance shared one auth rate-limit bucket.
/// </summary>
public class ForwardedHeadersSetupTests
{
    // An address on the Docker bridge, as nginx's container would have.
    private const string Nginx = "172.18.0.2";

    private static async Task<IPAddress?> ClientAddressAsync(string remote, string? forwardedFor)
    {
        var options = ForwardedHeadersSetup.BuildOptions(new ConfigurationBuilder().Build());
        var middleware = new ForwardedHeadersMiddleware(
            _ => Task.CompletedTask, NullLoggerFactory.Instance, Options.Create(options));

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        if (forwardedFor is not null)
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;

        await middleware.Invoke(context);
        return context.Connection.RemoteIpAddress;
    }

    [Fact]
    public async Task BehindCaddyAndNginx_ResolvesTheVisitor_NotCaddy()
    {
        // Caddy wrote the visitor; nginx appended Caddy's private address.
        var client = await ClientAddressAsync(Nginx, "198.51.100.9, 172.18.0.5");

        client.Should().Be(IPAddress.Parse("198.51.100.9"));
    }

    [Fact]
    public async Task ASpoofedEntryLeftOfTheVisitor_IsNeverReached()
    {
        // The caller sent "X-Forwarded-For: 1.2.3.4" themselves. The walk
        // stops at their own public address, which no proxy setting trusts.
        var client = await ClientAddressAsync(Nginx, "1.2.3.4, 198.51.100.9, 172.18.0.5");

        client.Should().Be(IPAddress.Parse("198.51.100.9"));
    }

    [Fact]
    public async Task BehindNginxAlone_ResolvesTheVisitor()
    {
        // The portfolio stack, and Cloudflare once nginx's realip has run.
        var client = await ClientAddressAsync(Nginx, "198.51.100.9");

        client.Should().Be(IPAddress.Parse("198.51.100.9"));
    }

    [Fact]
    public async Task AHeaderFromAnUntrustedPeer_IsIgnored()
    {
        // Something reaching the API directly from a public address cannot
        // choose its own identity for the rate limiter.
        var client = await ClientAddressAsync("203.0.113.7", "1.2.3.4");

        client.Should().Be(IPAddress.Parse("203.0.113.7"));
    }
}
