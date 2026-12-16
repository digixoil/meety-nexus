using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Meetings without a call. Nexus gets the link from Meety, hands it on and keeps nothing.</summary>
public static class MeetingEndpoints
{
    /// <param name="Url">Whoever has it can enter. It is shown only in this answer.</param>
    public sealed record MeetingAnswer(string Url);

    /// <summary>The user waits for it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    internal static void MapMeetingEndpoints(this RouteGroupBuilder api) =>
        api.MapPost("/meetings", CreateAsync).RequireRateLimiting(ClientLimits.Meetings)
            .WithName("CreateMeeting").WithSummary("Create a meeting without a call")
            .WithDescription("An ordinary meeting of Meety: whoever has the link can enter. Nexus keeps nothing of it and it does not make the user busy. "
                + "It ends by itself when nobody is in it.")
            .Produces<MeetingAnswer>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status429TooManyRequests);

    private static async Task<IResult> CreateAsync(
        MeetyClient meety, IOptions<MeetingOptions> options, TimeProvider time, HttpContext context, IHostApplicationLifetime lifetime)
    {
        if (!options.Value.OnRequest)
        {
            return OwnAccountEndpoints.Off("Meetings without a call are switched off.");
        }

        // Not the end of the request: Meety would create the meeting all the same.
        Meetings.MeetingAnswer answer = await meety.CreateAsync(null, time.GetUtcNow() + Patience, lifetime.ApplicationStopping).ConfigureAwait(false);
        return answer.Link is { } link
            ? TypedResults.Json(new MeetingAnswer(link), statusCode: StatusCodes.Status201Created)
            : answer.Failure is CallFailure.NoFreeMeeting
                ? Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.NoFreeMeeting, "No meeting is free at the moment. Try again later.")
                : Problems.Create(StatusCodes.Status503ServiceUnavailable, Problems.Unavailable, "Not available at the moment. Try again.");
    }
}
