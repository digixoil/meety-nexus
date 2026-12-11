using System.Collections.Concurrent;
using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Writes down when the devices were last in contact: with a request or with an open stream.
/// For each device at most once an hour, and not as part of a request. Once an hour it also deletes what nobody
/// needs any more: expired codes and, if the operator wants that, devices that were not used for long.</summary>
public sealed partial class DeviceContacts(
    Changes changes, DatabaseOwner owner, Subscriptions streams, IDbContextFactory<NexusDbContext> contexts, IOptions<DeviceOptions> options,
    TimeProvider time, ILogger<DeviceContacts> logger) : BackgroundService
{
    private static readonly TimeSpan Round = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Precision = TimeSpan.FromHours(1);
    private static readonly TimeSpan BetweenCleanups = TimeSpan.FromHours(1);

    /// <summary>After a long outage or with an old backup nobody has had a chance to be in contact.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<Guid, byte> _seen = [];
    private readonly Dictionary<Guid, DateTimeOffset> _written = [];
    private DateTimeOffset _nextCleanup;
    private bool _failing;

    internal void Note(Guid device) => _seen.TryAdd(device, 0);

    internal async Task WriteAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset old = time.GetUtcNow() - Precision;
        foreach (Guid device in _written.Where(entry => entry.Value <= old).Select(entry => entry.Key).ToArray())
        {
            _written.Remove(device);
        }

        Guid[] seen = [.. _seen.Keys];
        Guid[] due = [.. streams.Devices.Union(seen).Where(device => !_written.ContainsKey(device))];
        DateTimeOffset now = due.Length == 0 ? default : await changes.RunAsync([], async change =>
        {
            DateTimeOffset before = change.Now - Precision;
            await change.Database.Devices.Where(device => due.Contains(device.Id) && device.LastContactAt <= before)
                .ExecuteUpdateAsync(set => set.SetProperty(device => device.LastContactAt, change.Now), CancellationToken.None).ConfigureAwait(false);
            return change.Now;
        }, cancellationToken).ConfigureAwait(false);
        foreach (Guid device in due)
        {
            _written[device] = now;
        }

        foreach (Guid device in seen)
        {
            _seen.TryRemove(device, out _);
        }
    }

    internal async Task DeleteExpiredCodesAsync(CancellationToken cancellationToken) =>
        await changes.RunAsync([], change => change.Database.Codes.Where(code => code.ExpiresAt <= change.Now)
            .ExecuteDeleteAsync(CancellationToken.None), cancellationToken).ConfigureAwait(false);

    /// <summary>Call it after <see cref="WriteAsync"/>, so that the last contacts are known.</summary>
    internal async Task RemoveUnusedAsync(CancellationToken cancellationToken)
    {
        if (options.Value.RemoveAfterUnusedDays is not { } days || owner.Current is not { } ownership || time.GetUtcNow() - ownership.Since < Grace)
        {
            return;
        }

        TimeSpan unused = TimeSpan.FromDays(days);
        foreach ((Guid device, Guid user) in await UnusedAsync(time.GetUtcNow() - unused, cancellationToken).ConfigureAwait(false))
        {
            // Checked again with the user locked: it may have come back meanwhile. The user's unused code stays.
            bool removed = await changes.RunAsync([user], async change =>
            {
                DateTimeOffset before = change.Now - unused;
                return !_seen.ContainsKey(device) && !streams.Devices.Contains(device)
                    && await change.Database.Devices.AnyAsync(row => row.Id == device && row.LastContactAt < before, CancellationToken.None).ConfigureAwait(false)
                    && await change.SignOutAsync(user, device, keepCode: true).ConfigureAwait(false) > 0;
            }, cancellationToken, ownership).ConfigureAwait(false);
            if (removed)
            {
                UnusedRemoved(logger, device, user, days);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Round);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if (owner.Current is null)
                {
                    continue;
                }

#pragma warning disable CA1031 // A database that is away must not end the timer.
                try
                {
                    await WriteAsync(stoppingToken).ConfigureAwait(false);
                    if (time.GetUtcNow() >= _nextCleanup)
                    {
                        await DeleteExpiredCodesAsync(stoppingToken).ConfigureAwait(false);
                        await RemoveUnusedAsync(stoppingToken).ConfigureAwait(false);
                        _nextCleanup = time.GetUtcNow() + BetweenCleanups;
                    }

                    _failing = false;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    if (!_failing)
                    {
                        _failing = true;
                        CannotWrite(logger, exception);
                    }
                }
#pragma warning restore CA1031
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    private async Task<List<(Guid Device, Guid User)>> UnusedAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return [.. (await database.Devices.Where(device => device.LastContactAt < before).Select(device => new { device.Id, device.UserId })
                .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(device => (device.Id, device.UserId))];
        }
    }

    [LoggerMessage(EventId = 2101, Level = LogLevel.Information, Message = "Device {DeviceId} of user {UserId} removed: no contact for {Days} days")]
    private static partial void UnusedRemoved(ILogger logger, Guid deviceId, Guid userId, int days);

    [LoggerMessage(EventId = 2100, Level = LogLevel.Warning, Message = "The last contact of devices cannot be written, or old ones not be removed, at the moment; trying again")]
    private static partial void CannotWrite(ILogger logger, Exception exception);
}
