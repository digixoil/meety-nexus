using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Events;

/// <summary>The open event streams of all devices, only in memory. Announcing sets a number in each
/// stream and cannot block; every stream writes for itself.</summary>
public sealed class Subscriptions(DatabaseOwner owner, EventTimes times, IHostApplicationLifetime lifetime) : INotifier
{
    /// <summary>One per tab. Beyond that the oldest one is closed, because it can belong to a
    /// connection that broke without notice.</summary>
    public const int MaxPerDevice = 10;

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, List<Subscription>> _byUser = [];

    internal int Count
    {
        get
        {
            lock (_lock)
            {
                return _byUser.Values.Sum(streams => streams.Count);
            }
        }
    }

    /// <summary>Registers a stream. From here on no change is missed, so check only afterwards
    /// whether the device is still signed in, and then begin to write.</summary>
    /// <exception cref="ChangeRefusedException">This server does not own the database at the moment,
    /// so it does not learn about changes.</exception>
    public Subscription Open(Guid user, Guid device, CancellationToken clientGone)
    {
        Ownership ownership = owner.Current ?? throw new ChangeRefusedException(ChangeRefusal.NotOwner);
        Subscription stream = new(device, times, CancellationTokenSource.CreateLinkedTokenSource(clientGone, ownership.Lost, lifetime.ApplicationStopping), Forget);
        Subscription? oldest = null;
        lock (_lock)
        {
            if (!_byUser.TryGetValue(user, out List<Subscription>? streams))
            {
                _byUser[user] = streams = [];
            }

            if (streams.Count(open => open.Device == device) >= MaxPerDevice)
            {
                oldest = streams.First(open => open.Device == device);
                streams.Remove(oldest);
            }

            streams.Add(stream);
        }

        oldest?.Close();
        return stream;

        void Forget(Subscription closed)
        {
            lock (_lock)
            {
                if (_byUser.TryGetValue(user, out List<Subscription>? streams) && streams.Remove(closed) && streams.Count == 0)
                {
                    _byUser.Remove(user);
                }
            }
        }
    }

    public void Changed(IReadOnlyDictionary<Guid, long> revisions)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        foreach ((Guid user, long revision) in revisions)
        {
            foreach (Subscription stream in Of(user))
            {
                stream.Announce(revision);
            }
        }
    }

    /// <summary>The clients come back and read what is true.</summary>
    public void Uncertain(IReadOnlyCollection<Guid> users)
    {
        ArgumentNullException.ThrowIfNull(users);
        foreach (Subscription stream in users.SelectMany(Of))
        {
            stream.Close();
        }
    }

    private Subscription[] Of(Guid user)
    {
        lock (_lock)
        {
            return _byUser.TryGetValue(user, out List<Subscription>? streams) ? [.. streams] : [];
        }
    }
}
