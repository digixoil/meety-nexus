using System.Threading.RateLimiting;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Nobody can fill the mailbox of somebody else.</summary>
public sealed class EmailLimits(IOptions<EmailOptions> options) : IDisposable
{
    private const int PerMinute = 2;

    private readonly PartitionedRateLimiter<(EmailCodePurpose, string)> _limits = PartitionedRateLimiter.CreateChained(
        Limit(PerMinute, TimeSpan.FromMinutes(1)), Limit(options.Value.MailsPerHour, TimeSpan.FromHours(1)));

    public bool Allows(EmailCodePurpose purpose, string addressKey)
    {
        using RateLimitLease lease = _limits.AttemptAcquire((purpose, addressKey));
        return lease.IsAcquired;
    }

    public void Dispose() => _limits.Dispose();

    private static PartitionedRateLimiter<(EmailCodePurpose, string)> Limit(int count, TimeSpan window) =>
        PartitionedRateLimiter.Create<(EmailCodePurpose, string), (EmailCodePurpose, string)>(who => RateLimitPartition.GetSlidingWindowLimiter(
            who, _ => new SlidingWindowRateLimiterOptions { PermitLimit = count, Window = window, SegmentsPerWindow = 6, QueueLimit = 0 }));
}
