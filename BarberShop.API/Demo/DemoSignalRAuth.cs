using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace BarberShop.API.Demo;

// Browsers can't set an Authorization header on WebSocket (or EventSource)
// requests, so the SignalR client sends the JWT as ?access_token=… on those
// transports. JwtBearer ignores the query string by default, which made the
// WebSocket request anonymous while its /negotiate call (sent with the header)
// was authenticated — SignalR rejects that user mismatch with 403, and the
// client fell back to long polling after logging console errors.
//
// Portfolio only: reads the token from the query string for the hub paths.
public static class DemoSignalRAuth
{
    private static readonly PathString[] HubPaths =
    [
        "/appointmentsHub", "/workersHub", "/servicesHub", "/customersHub",
        "/usersHub", "/reviewsHub", "/scheduleHub", "/workerSchedulesHub",
    ];

    public static void UseQueryStringTokenForHubs(JwtBearerOptions options)
    {
        options.Events ??= new JwtBearerEvents();
        var previous = options.Events.OnMessageReceived;
        options.Events.OnMessageReceived = async context =>
        {
            await previous(context);
            ReadTokenFromQuery(context);
        };
    }

    public static void ReadTokenFromQuery(MessageReceivedContext context)
    {
        if (!string.IsNullOrEmpty(context.Token))
            return;

        var path = context.HttpContext.Request.Path;
        if (!HubPaths.Any(hub => path.StartsWithSegments(hub)))
            return;

        var token = context.Request.Query["access_token"].ToString();
        if (!string.IsNullOrEmpty(token))
            context.Token = token;
    }
}
