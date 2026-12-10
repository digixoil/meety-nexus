using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Events;
using Microsoft.AspNetCore.Http.Features;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>The stream that tells a device when to fetch.</summary>
public static class EventEndpoints
{
    /// <summary>Without metrics of the request: it lasts as long as the page is open, which says
    /// nothing about how fast the server answers.</summary>
    internal static void MapEventEndpoints(this RouteGroupBuilder api) => api.MapGet("/events", StreamAsync).DisableHttpMetrics();

    private static async Task StreamAsync(HttpContext context, Subscriptions subscriptions, AccountService accounts)
    {
        SignedInDevice device = context.Device();
        using Subscription subscription = subscriptions.Open(device.User.Id, device.DeviceId, context.RequestAborted);

        // Again, now that the subscription is registered: whoever removes the device at this moment either
        // finds the subscription, or has finished before this check.
        await accounts.RequireSignedInAsync(device, context.RequestAborted).ConfigureAwait(false);

        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers["X-Accel-Buffering"] = "no"; // Some reverse proxies collect answers otherwise.
        if (!await subscription.WriteToAsync(context.Response.Body).ConfigureAwait(false))
        {
            context.Abort();
        }
    }
}
