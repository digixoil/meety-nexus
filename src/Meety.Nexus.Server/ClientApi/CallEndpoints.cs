using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Starting calls and acting on them.</summary>
public static class CallEndpoints
{
    private const string Problem = "application/problem+json";

    /// <param name="RequestId">Chosen by the client; the same when it repeats the request.</param>
    /// <param name="UserId">Who is called.</param>
    /// <param name="Type">What the caller has in mind: audio or video.</param>
    /// <param name="EndCall">A forgotten call that shall end first, after asking the user.</param>
    public sealed record StartRequest(Guid? RequestId, Guid? UserId, CallType? Type, Guid? EndCall = null);

    public sealed record OtherUser(Guid Id, string DisplayName);

    /// <param name="Id">Of the call, not of the meeting.</param>
    /// <param name="Version">Grows with every state. Data with a lower version is out of date.</param>
    /// <param name="Type">Audio or video.</param>
    /// <param name="Role">Of the own user.</param>
    /// <param name="State">See the rules of calls.</param>
    /// <param name="OtherUser">The other person.</param>
    /// <param name="SecondsLeft">Whole seconds until this state ends by itself; <c>null</c> once the call is
    /// over.</param>
    /// <param name="OnThisDevice">This device started or accepted the call. Only such a device can join.</param>
    /// <param name="Failure">Why the call has the state <c>failed</c>.</param>
    public sealed record CallAnswer(
        Guid Id, int Version, CallType Type, CallRole Role, CallState State, OtherUser OtherUser, int? SecondsLeft, bool OnThisDevice,
        CallFailure? Failure);

    /// <param name="Revision">Grows with every change to a call of this user.</param>
    /// <param name="Current">The call that is not over, if there is one.</param>
    public sealed record SituationAnswer(long Revision, CallAnswer? Current);

    /// <param name="Revision">As in <see cref="SituationAnswer"/>.</param>
    /// <param name="Current">As in <see cref="SituationAnswer"/>.</param>
    /// <param name="Call">The call the request was about, also if it is over.</param>
    public sealed record ActionAnswer(long Revision, CallAnswer? Current, CallAnswer? Call);

    /// <param name="Url">The link to the meeting. Whoever has it can enter the meeting, so it is kept
    /// only in memory.</param>
    public sealed record JoinAnswer(string Url);

    /// <summary>Something else was first. The problem says what is true now, like a success.</summary>
    /// <param name="Type">What was refused. It keeps its meaning; the texts may change.</param>
    /// <param name="Title">For developers.</param>
    /// <param name="Status">409.</param>
    /// <param name="Revision">As in <see cref="ActionAnswer"/>.</param>
    /// <param name="Current">As in <see cref="ActionAnswer"/>.</param>
    /// <param name="Call">As in <see cref="ActionAnswer"/>.</param>
    public sealed record RefusedAnswer(string Type, string Title, int Status, long Revision, CallAnswer? Current, CallAnswer? Call);

    /// <summary>It has no revision, because it says nothing about the current call.</summary>
    public sealed record OneCallAnswer(CallAnswer Call);

    internal static void MapCallEndpoints(this RouteGroupBuilder api)
    {
        Change(api.MapPost("/calls", StartAsync).RequireRateLimiting(RequestLimits.Calls))
            .WithName("StartCall").WithSummary("Call another user")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.MapGet("/calls/current", CurrentAsync).WithName("CurrentCall").WithSummary("What is true now for the own user");
        api.MapGet("/calls/{id:guid}", FindAsync).WithName("OneCall").WithSummary("One call, also if it is over")
            .Produces<OneCallAnswer>().ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPost("/calls/{id:guid}/join", JoinAsync).WithName("JoinMeeting").WithSummary("The link to the meeting of a call that is ready")
            .Produces<JoinAnswer>().ProducesProblem(StatusCodes.Status404NotFound)
            .Produces<RefusedAnswer>(StatusCodes.Status409Conflict, Problem);
        foreach ((string path, CallAction action, string summary) in (ReadOnlySpan<(string, CallAction, string)>)
            [
                ("ringing", CallAction.ReportRinging, "Say that this device has begun to present the call"),
                ("accept", CallAction.Accept, "Accept on this device"), ("decline", CallAction.Decline, "Decline for all devices"),
                ("cancel", CallAction.Cancel, "Cancel an own call"), ("hang-up", CallAction.HangUp, "End the call, but not the meeting"),
            ])
        {
            Change(api.MapPost($"/calls/{{id:guid}}/{path}", async (Guid id, CallService calls, TimeProvider time, HttpContext context) =>
                Answer(await calls.ActAsync(context.Device(), id, action, context.RequestAborted).ConfigureAwait(false), time)))
                .WithName(action.ToString()).WithSummary(summary);
        }

        static RouteHandlerBuilder Change(RouteHandlerBuilder endpoint) => endpoint
            .Produces<ActionAnswer>().ProducesProblem(StatusCodes.Status404NotFound)
            .Produces<RefusedAnswer>(StatusCodes.Status409Conflict, Problem);
    }

    private static async Task<IResult> StartAsync(StartRequest request, CallService calls, TimeProvider time, HttpContext context) =>
        request is not { RequestId: { } requestId, UserId: { } user, Type: { } type }
            ? Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidCall, "A call needs requestId, userId and type.")
            : Answer(await calls.StartAsync(context.Device(), new StartOrder(requestId, user, type, request.EndCall), context.RequestAborted).ConfigureAwait(false), time);

    private static async Task<SituationAnswer> CurrentAsync(CallService calls, TimeProvider time, HttpContext context)
    {
        Situation situation = await calls.SituationAsync(context.Device(), context.RequestAborted).ConfigureAwait(false);
        return new SituationAnswer(situation.Revision, Answer(situation.Current, time));
    }

    private static async Task<IResult> FindAsync(Guid id, CallService calls, TimeProvider time, HttpContext context) =>
        Answer(await calls.FindAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false), time) is { } call
            ? TypedResults.Ok(new OneCallAnswer(call))
            : UnknownCall();

    private static async Task<IResult> JoinAsync(Guid id, MeetingJoining joining, TimeProvider time, HttpContext context)
    {
        (CallResult result, string? link) = await joining.JoinAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false);
        return link is null ? Answer(result, time) : TypedResults.Ok(new JoinAnswer(link));
    }

    private static IResult Answer(CallResult result, TimeProvider time)
    {
        ActionAnswer? now = result.Situation is { } situation
            ? new ActionAnswer(situation.Revision, Answer(situation.Current, time), Answer(result.Call, time))
            : null;
        return result.Outcome switch
        {
            CallOutcome.Done => TypedResults.Ok(now),
            CallOutcome.UnknownCall => UnknownCall(),
            CallOutcome.UnknownUser => Problems.Create(StatusCodes.Status404NotFound, Problems.UserNotFound, "There is no such user."),
            CallOutcome.Refused => Conflict(Problems.CallMovedOn, "The call has moved on."),
            CallOutcome.InACall => Conflict(Problems.InACall, "You are in a call."),
            CallOutcome.OnAnotherDevice => Conflict(Problems.OnAnotherDevice, "Join on the device that has the call."),
            CallOutcome.RequestIdReused => Conflict(Problems.RequestIdReused, "This request ID was used for another call."),
            _ => throw new InvalidOperationException($"No answer for {result.Outcome}."),
        };

        // With the same content as a success, so that the client can go on from here.
        IResult Conflict(string type, string title) => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict, type: type, title: title,
            extensions: new Dictionary<string, object?> { ["revision"] = now!.Revision, ["current"] = now.Current, ["call"] = now.Call });
    }

    /// <summary>The same for a call of other people as for one that does not exist.</summary>
    private static ProblemHttpResult UnknownCall() => Problems.Create(StatusCodes.Status404NotFound, Problems.CallNotFound, "There is no such call.");

    private static CallAnswer? Answer(CallView? call, TimeProvider time) => call is null ? null : new CallAnswer(
        call.Id, call.Version, call.Type, call.Role, call.State, new OtherUser(call.OtherUserId, call.OtherDisplayName),
        call.Deadline is { } deadline ? Math.Max(0, (int)(deadline - time.GetUtcNow()).TotalSeconds) : null, call.OnThisDevice, call.Failure);
}
