using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Hands out the link to a meeting.</summary>
public sealed partial class MeetingJoining(CallService calls, MeetingLinks links, ILogger<MeetingJoining> logger)
{
    /// <returns>The link, or the result that says why there is none.</returns>
    public async Task<(CallResult Result, string? Link)> JoinAsync(SignedInDevice device, Guid call, CancellationToken cancellationToken)
    {
        (CallResult result, string? protectedLink) = await calls.MeetingLinkAsync(device, call, cancellationToken).ConfigureAwait(false);
        if (protectedLink is null)
        {
            return (result, null);
        }

        if (links.Unprotect(call, protectedLink) is { } link)
        {
            return (result, link);
        }

        Unreadable(logger, call);
        await calls.EndUnreadableAsync(call, CancellationToken.None).ConfigureAwait(false);
        (result, _) = await calls.MeetingLinkAsync(device, call, cancellationToken).ConfigureAwait(false);
        return (result, null);
    }

    [LoggerMessage(EventId = 4200, Level = LogLevel.Error,
        Message = "The link of call {CallId} cannot be decrypted, so the call was ended. The key in the database is missing or was replaced")]
    private static partial void Unreadable(ILogger logger, Guid callId);
}
