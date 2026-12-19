using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Tests shorten the times.</summary>
public sealed record PresenceTimes
{
    /// <summary>How often the open streams are looked at. Changes in between become one.</summary>
    public TimeSpan Round { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>For so long somebody without a stream still counts as connected: a page that is loaded again or a short
    /// trouble of the network is no news.</summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>Who of the people that a user has saved is connected. Only people who saved each other see it, and only as
/// long as they do not hide. Whoever hides, is not connected, or has not saved the other one looks the same.</summary>
public sealed partial class PresenceService(
    Subscriptions streams, IDbContextFactory<NexusDbContext> contexts, Changes changes, PresenceTimes times,
    IOptions<AccountOptions> options, ILogger<PresenceService> logger) : BackgroundService
{
    private readonly Lock _lock = new();

    /// <summary>Who counts as connected, and since when there is no stream any more.</summary>
    private readonly Dictionary<Guid, long?> _connected = [];

    /// <summary>Who has come or gone. The people who see them are told, if they do not hide.</summary>
    private readonly HashSet<Guid> _moved = [];

    /// <summary>Who has to look again, for another reason.</summary>
    private readonly HashSet<Guid> _tell = [];

    public bool IsOn => options.Value.Presence;

    /// <summary>Those whom the user may see as connected.</summary>
    public async Task<IReadOnlyList<Guid>> ConnectedAsync(Guid viewer, CancellationToken cancellationToken)
    {
        if (!IsOn)
        {
            return [];
        }

        Guid[] connected;
        lock (_lock)
        {
            connected = [.. _connected.Keys];
        }

        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await Mutual(database, viewer).Where(id => connected.Contains(id))
                .Join(database.Users.Where(user => user.ShowsPresence && !user.Disabled), id => id, user => user.Id, (id, _) => id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<bool> ShowsAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Users.Where(user => user.Id == device.User.Id).Select(user => (bool?)user.ShowsPresence)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw new SignedOutException();
        }
    }

    /// <summary>Shows or hides the own user.</summary>
    public async Task ShowAsync(SignedInDevice device, bool show, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        Guid[] viewers = await changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            User user = await change.Database.Users.SingleAsync(row => row.Id == me, CancellationToken.None).ConfigureAwait(false);
            if (user.ShowsPresence == show)
            {
                return [];
            }

            user.ShowsPresence = show;
            await change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            return await Mutual(change.Database, me).ToArrayAsync(CancellationToken.None).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        Tell(viewers);
    }

    /// <summary>These people have to look again, for example because somebody has removed them. Switched off, nobody
    /// looks, and nothing may pile up.</summary>
    public void Tell(params IEnumerable<Guid> viewers)
    {
        if (!IsOn)
        {
            return;
        }

        lock (_lock)
        {
            _tell.UnionWith(viewers);
        }
    }

    /// <summary>For tests: how many people are waiting to be told.</summary>
    internal int Waiting
    {
        get
        {
            lock (_lock)
            {
                return _tell.Count + _moved.Count;
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsOn)
        {
            return;
        }

        using PeriodicTimer timer = new(times.Round);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await LookAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>Whoever has saved the user and was saved by them.</summary>
    private static IQueryable<Guid> Mutual(NexusDbContext database, Guid user) =>
        from mine in database.Directory
        join theirs in database.Directory on new { A = mine.OwnerId, B = mine.UserId } equals new { A = theirs.UserId, B = theirs.OwnerId }
        where mine.OwnerId == user
        select mine.UserId;

    private async Task LookAsync(CancellationToken stopping)
    {
        IReadOnlySet<Guid> listening = streams.Users;
        Guid[] moved, tell;
        lock (_lock)
        {
            long now = Environment.TickCount64;
            foreach (Guid user in listening)
            {
                if (!_connected.ContainsKey(user))
                {
                    _moved.Add(user);
                }

                _connected[user] = null;
            }

            foreach ((Guid user, long? since) in _connected.Where(entry => !listening.Contains(entry.Key)).ToArray())
            {
                if (since is null)
                {
                    _connected[user] = now;
                }
                else if (now - since >= times.Grace.TotalMilliseconds)
                {
                    _connected.Remove(user);
                    _moved.Add(user);
                }
            }

            (moved, tell) = ([.. _moved], [.. _tell]);
        }

        if (moved.Length == 0 && tell.Length == 0)
        {
            return;
        }

#pragma warning disable CA1031 // A database that is away must not end the rounds. What is left stays for the next one.
        try
        {
            Guid[] viewers = moved.Length == 0 ? [] : await ViewersAsync(moved, [.. listening], stopping).ConfigureAwait(false);
            foreach (Guid viewer in viewers.Concat(tell).Distinct())
            {
                streams.AnnouncePresence(viewer);
            }

            lock (_lock)
            {
                _moved.ExceptWith(moved);
                _tell.ExceptWith(tell);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            CannotTell(logger, exception);
        }
#pragma warning restore CA1031
    }

    private async Task<Guid[]> ViewersAsync(Guid[] moved, Guid[] listening, CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await (
                from user in database.Users
                where moved.Contains(user.Id) && user.ShowsPresence
                join mine in database.Directory on user.Id equals mine.OwnerId
                join theirs in database.Directory on new { A = mine.OwnerId, B = mine.UserId } equals new { A = theirs.UserId, B = theirs.OwnerId }
                where listening.Contains(mine.UserId)
                select mine.UserId).Distinct().ToArrayAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 2008, Level = LogLevel.Warning, Message = "Nobody can be told at the moment who is connected; trying again")]
    private static partial void CannotTell(ILogger logger, Exception exception);
}
