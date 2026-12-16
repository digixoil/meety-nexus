using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Http.Features;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>The stream that tells a device when to fetch.</summary>
public static class EventEndpoints
{
    /// <summary>Without metrics of the request: it lasts as long as the page is open, which says
    /// nothing about how fast the server answers.</summary>
    internal static void MapEventEndpoints(this RouteGroupBuilder api) => api.MapGet("/events", StreamAsync).DisableHttpMetrics()
        .WithName("Events").WithSummary("Says when there is something to fetch")
        .WithDescription("A stream of named events with JSON data. `sync` with `{}` is the first one: fetch the current call and who is connected. "
            + "`call` with `{\"revision\":44}`: fetch it if the number is higher than the known one. `presence` with `{}`: fetch who is connected. `heartbeat` with `{}` comes after 5 seconds without another event. "
            + "Send a random `stream` ID, the same for every attempt: a new stream then replaces the earlier one, whose broken connection the server may not have noticed.")
        .Produces<string>(StatusCodes.Status200OK, "text/event-stream").ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static async Task StreamAsync(HttpContext context, Guid? stream, Subscriptions subscriptions, AccountService accounts)
    {
        SignedInDevice device = context.Device();
        using Subscription? subscription = subscriptions.Open(device.User.Id, device.DeviceId, stream, context.RequestAborted);
        if (subscription is null)
        {
            context.Response.Headers.RetryAfter = "10"; // Until a tab is closed, trying faster does not help.
            await Problems.Create(StatusCodes.Status429TooManyRequests, Problems.TooManyStreams, "Nexus is open in too many tabs. Close one.")
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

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
