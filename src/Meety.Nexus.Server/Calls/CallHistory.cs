using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Calls;

/// <summary>A call that is over, as one of its two people sees it. Missed means that this user was
/// called and did not get to answer; new, that they have not seen that yet.</summary>
public sealed record PastCall(
    Guid Id, CallType Type, CallRole Role, CallState State, bool Missed, bool New, DateTimeOffset StartedAt,
    PastPerson? Other, CallFailure? Failure, CallEndReason? EndReason);

/// <summary>The other person, unless removed since. Whoever is disabled cannot be called.</summary>
public sealed record PastPerson(Guid Id, string DisplayName, string? Picture, bool CanBeCalled);

/// <param name="Revision">Of the user. The calls are from this moment or later.</param>
/// <param name="Calls">Newest first.</param>
/// <param name="More">There are older ones.</param>
/// <param name="NewMissed">How many missed calls are new, also if they are not among these.</param>
public sealed record PastCalls(long Revision, IReadOnlyList<PastCall> Calls, bool More, int NewMissed);

internal static class CallHistory
{
    public const int PageSize = 50;

    /// <summary>Somebody who hangs up after accepting also leaves a cancelled call behind, which is not missed.</summary>
    public static IQueryable<Call> MissedBy(this IQueryable<Call> calls, Guid user) => calls.Missed().Where(call => call.RecipientId == user);

    /// <summary>Calls that their recipients have missed and not cleared, whoever they are.</summary>
    public static IQueryable<Call> Missed(this IQueryable<Call> calls) => calls.Where(call =>
        call.RecipientId != null && !call.ClearedByRecipient && call.AcceptedAt == null
        && (call.State == CallState.Missed || call.State == CallState.Unavailable || call.State == CallState.Busy || call.State == CallState.Cancelled));

    /// <summary>Without those that the user has cleared. The other person still sees them.</summary>
    /// <param name="database">To read from.</param>
    /// <param name="user">Whose history.</param>
    /// <param name="missed">Only missed calls.</param>
    /// <param name="before">Only calls older than this one. If it is gone, there are no older ones.</param>
    /// <param name="cancellationToken">Ends the query.</param>
    public static async Task<PastCalls> HistoryAsync(
        this NexusDbContext database, Guid user, bool missed, Guid? before, CancellationToken cancellationToken)
    {
        long revision = await database.Users.Where(row => row.Id == user).Select(row => row.Revision).SingleAsync(cancellationToken).ConfigureAwait(false);
        int unseen = await database.Calls.MissedBy(user).CountAsync(call => !call.SeenByRecipient, cancellationToken).ConfigureAwait(false);
        IQueryable<Call> own = database.Calls.Where(call => call.EndedAt != null
            && ((call.CallerId == user && !call.ClearedByCaller) || (call.RecipientId == user && !call.ClearedByRecipient)));
        IQueryable<Call> wanted = own;
        if (before is { } id)
        {
            wanted = wanted.Where(call => own.Any(last => last.Id == id && EF.Functions.LessThan(
                ValueTuple.Create(call.CreatedAt, call.Id), ValueTuple.Create(last.CreatedAt, last.Id))));
        }

        if (missed)
        {
            wanted = wanted.MissedBy(user);
        }

        var found = await (
            from call in wanted
            join person in database.Users on call.CallerId == user ? call.RecipientId : call.CallerId equals (Guid?)person.Id into people
            from other in people.DefaultIfEmpty()
            orderby call.CreatedAt descending, call.Id descending
            select new { Call = call, Other = other }).AsNoTracking().Take(PageSize + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new PastCalls(revision, [.. found.Take(PageSize).Select(row => View(row.Call, row.Other, user))], found.Count > PageSize, unseen);
    }

    private static PastCall View(Call call, User? other, Guid user)
    {
        bool missed = call.RecipientId == user && IsMissed(call);
        return new PastCall(
            call.Id, call.Type, call.CallerId == user ? CallRole.Caller : CallRole.Recipient, call.State, missed, missed && !call.SeenByRecipient,
            call.CreatedAt, other is null ? null : new PastPerson(other.Id, other.DisplayName, other.Picture, !other.Disabled), call.Failure, call.EndReason);
    }

    private static bool IsMissed(Call call) =>
        call.AcceptedAt is null && call.State is (CallState.Missed or CallState.Unavailable or CallState.Busy or CallState.Cancelled);
}
