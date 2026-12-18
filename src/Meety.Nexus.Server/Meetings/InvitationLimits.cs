using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Nobody sends much mail to others through the mail server of the operator. In memory: a restart begins
/// again, which is acceptable for a limit of a day.</summary>
public sealed class InvitationLimits(IOptions<MeetingOptions> options) : IDisposable
{
    /// <summary>Addresses for one meeting, the own one included.</summary>
    public const int PerMeeting = 10;

    private readonly PartitionedRateLimiter<Guid> _limits = PartitionedRateLimiter.Create<Guid, Guid>(user => RateLimitPartition.GetSlidingWindowLimiter(
        user, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = options.Value.InvitationsPerDay,
            Window = TimeSpan.FromDays(1),
            SegmentsPerWindow = 24,
            QueueLimit = 0,
        }));

    /// <summary>Counts them if they are allowed.</summary>
    public bool Allows(Guid user, int mails)
    {
        using RateLimitLease lease = _limits.AttemptAcquire(user, mails);
        return lease.IsAcquired;
    }

    public void Dispose() => _limits.Dispose();
}
