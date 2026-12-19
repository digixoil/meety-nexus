using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Nobody sends much mail to others through the mail server of the operator: at most
/// <see cref="MeetingOptions.InvitationsPerDay"/> mails to others per user in the last 24 hours. Only mails that were
/// handed to the mail queue count: a request that is refused afterwards (a full queue, wrong times, Meety away) gives
/// its share back. In memory: a restart begins again, which is acceptable for a limit of a day.</summary>
public sealed class InvitationLimits(IOptions<MeetingOptions> options, TimeProvider time)
{
    /// <summary>Addresses for one meeting, the own one included.</summary>
    public const int PerMeeting = 10;

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>How often the shares of all users are looked at, so that users who send nothing more are forgotten.</summary>
    private static readonly TimeSpan Sweep = TimeSpan.FromHours(1);

    private readonly Dictionary<Guid, List<Share>> _sent = [];
    private DateTimeOffset _swept = time.GetUtcNow();

    /// <summary>For tests: the users with shares.</summary>
    internal int Users
    {
        get
        {
            lock (_sent)
            {
                return _sent.Count;
            }
        }
    }

    /// <summary>The limit per user and day.</summary>
    public int PerDay => options.Value.InvitationsPerDay;

    /// <summary>Holds <paramref name="mails"/> of the user's allowance until the reservation is kept or disposed.
    /// <see langword="null"/> if they do not fit into what is left today; a number above <see cref="PerDay"/> never
    /// fits.</summary>
    public Reservation? Reserve(Guid user, int mails)
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_sent)
        {
            if (now - _swept >= Sweep)
            {
                _swept = now;
                foreach ((Guid someone, List<Share> theirs) in _sent.ToList())
                {
                    if (theirs.RemoveAll(share => share.At <= now - Day) > 0 && theirs.Count == 0)
                    {
                        _sent.Remove(someone);
                    }
                }
            }

            if (!_sent.TryGetValue(user, out List<Share>? shares))
            {
                shares = [];
                _sent[user] = shares;
            }

            shares.RemoveAll(share => share.At <= now - Day);
            if (shares.Sum(share => share.Mails) + mails > PerDay)
            {
                if (shares.Count == 0)
                {
                    _sent.Remove(user);
                }

                return null;
            }

            Share taken = new(now, mails);
            shares.Add(taken);
            return new Reservation(this, user, taken);
        }
    }

    private void GiveBack(Guid user, Share share)
    {
        lock (_sent)
        {
            if (_sent.TryGetValue(user, out List<Share>? shares) && shares.Remove(share) && shares.Count == 0)
            {
                _sent.Remove(user);
            }
        }
    }

    /// <summary>A class, not a record: two equal shares are still two.</summary>
    internal sealed class Share(DateTimeOffset at, int mails)
    {
        public DateTimeOffset At { get; } = at;

        public int Mails { get; } = mails;
    }

    /// <summary>A share of the allowance. <see cref="Keep"/> once the mails are queued; otherwise disposing gives it
    /// back.</summary>
    public sealed class Reservation : IDisposable
    {
        private readonly InvitationLimits _limits;
        private readonly Guid _user;
        private readonly Share _share;
        private bool _kept;

        internal Reservation(InvitationLimits limits, Guid user, Share share) => (_limits, _user, _share) = (limits, user, share);

        public void Keep() => _kept = true;

        public void Dispose()
        {
            if (!_kept)
            {
                _kept = true;
                _limits.GiveBack(_user, _share);
            }
        }
    }
}
