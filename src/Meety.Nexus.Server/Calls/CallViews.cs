using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Calls;

/// <summary>A call as one of its two people sees it.</summary>
public sealed record CallView(
    Guid Id, int Version, CallType Type, CallRole Role, CallState State, DateTimeOffset? Deadline,
    Guid OtherUserId, string OtherDisplayName, string? OtherPicture, bool OnThisDevice, CallFailure? Failure, CallEndReason? EndReason);

/// <summary>What is going on for a user now. All values come from the same moment.</summary>
public sealed record Situation(long Revision, long SettingsVersion, CallView? Current);

internal static class CallViews
{
    /// <summary>One query, so that revision and call fit together.</summary>
    public static async Task<Situation> SituationAsync(this NexusDbContext database, Guid user, Guid device, CancellationToken cancellationToken)
    {
        var found = await (
            from own in database.Users
            where own.Id == user
            join active in database.ActiveCalls on own.Id equals active.UserId into actives
            from active in actives.DefaultIfEmpty()
            join row in database.Calls on active.CallId equals row.Id into calls
            from call in calls.DefaultIfEmpty()
            join person in database.Users on call.CallerId == user ? call.RecipientId : call.CallerId equals (Guid?)person.Id into people
            from other in people.DefaultIfEmpty()
            select new { own.Revision, own.SettingsVersion, Call = call, Other = other }).AsNoTracking().SingleAsync(cancellationToken).ConfigureAwait(false);
        return new Situation(found.Revision, found.SettingsVersion, found.Call is null ? null : View(found.Call, found.Other!, user, device));
    }

    /// <returns><c>null</c> if there is no such call, the user does not take part in it, or the other person has
    /// been removed.</returns>
    public static async Task<CallView?> CallAsync(this NexusDbContext database, Guid id, Guid user, Guid device, CancellationToken cancellationToken)
    {
        var found = await (
            from call in database.Calls
            where call.Id == id && (call.CallerId == user || call.RecipientId == user)
            join other in database.Users on call.CallerId == user ? call.RecipientId : call.CallerId equals (Guid?)other.Id
            select new { Call = call, Other = other }).AsNoTracking().SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : View(found.Call, found.Other, user, device);
    }

    private static CallView View(Call call, User other, Guid user, Guid device)
    {
        CallRole role = call.CallerId == user ? CallRole.Caller : CallRole.Recipient;
        return new CallView(
            call.Id, call.Version, call.Type, role, call.State, call.Deadline, other.Id, other.DisplayName, other.Picture,
            (role is CallRole.Caller ? call.CallingDeviceId : call.AcceptingDeviceId) == device, call.Failure, call.EndReason);
    }
}
