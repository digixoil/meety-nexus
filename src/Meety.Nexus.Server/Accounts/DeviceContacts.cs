using System.Collections.Concurrent;
using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Writes down when the devices were last in contact: with a request or with an open stream.
/// For each device at most once an hour, and not as part of a request.</summary>
public sealed partial class DeviceContacts(
    Changes changes, DatabaseOwner owner, Subscriptions streams, TimeProvider time, ILogger<DeviceContacts> logger) : BackgroundService
{
    private static readonly TimeSpan Round = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Precision = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<Guid, byte> _seen = [];
    private readonly Dictionary<Guid, DateTimeOffset> _written = [];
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

    [LoggerMessage(EventId = 2100, Level = LogLevel.Warning, Message = "The last contact of devices cannot be written at the moment; trying again")]
    private static partial void CannotWrite(ILogger logger, Exception exception);
}
