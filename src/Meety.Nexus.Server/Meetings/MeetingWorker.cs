using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Wakes the worker as soon as a call has changed. Without it an accepted call would wait
/// for the next round.</summary>
public sealed class MeetingWakeUp : INotifier
{
    private readonly Channel<bool> _news = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Changed(IReadOnlyDictionary<Guid, long> revisions) => Wake();

    public void Uncertain(IReadOnlyCollection<Guid> users) => Wake();

    internal void Wake() => _news.Writer.TryWrite(true);

    internal async Task WaitAsync(TimeSpan atMost, CancellationToken cancellationToken)
    {
        await ((Task)_news.Reader.WaitToReadAsync(cancellationToken).AsTask()).WaitAsync(atMost, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        cancellationToken.ThrowIfCancellationRequested();
        _news.Reader.TryRead(out _);
    }
}

/// <summary>Gets a meeting for every accepted call. It finds its work in the database, so it does
/// not matter whether the device that accepted is still there.</summary>
public sealed partial class MeetingWorker(
    CallService calls, MeetyClient meety, MeetingLinks links, MeetingWakeUp wakeUp, DatabaseOwner owner, TimeProvider time, ILogger<MeetingWorker> logger)
    : BackgroundService
{
    private const int MaxAtATime = 4;
    private static readonly TimeSpan Round = TimeSpan.FromMilliseconds(500);

    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private Ownership? _cleaned;
    private bool _failing;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                if (owner.Current is { } ownership)
                {
                    await LookAsync(ownership, stoppingToken).ConfigureAwait(false);
                }

                await wakeUp.WaitAsync(Round, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. What is not finished fails after the next start.
        }

        await Task.WhenAll(_running.Values).ConfigureAwait(false);
    }

    private async Task LookAsync(Ownership ownership, CancellationToken stoppingToken)
    {
#pragma warning disable CA1031 // A database that is away must not end the worker.
        try
        {
            if (ownership != _cleaned)
            {
                // Nobody knows whether Meety has created these meetings.
                await calls.FailInterruptedAsync(ownership.Since, stoppingToken).ConfigureAwait(false);
                _cleaned = ownership;
            }

            int free = MaxAtATime - _running.Count;
            foreach (Guid call in free > 0 ? await calls.WithoutMeetingAsync([.. _running.Keys], free, stoppingToken).ConfigureAwait(false) : [])
            {
                _running[call] = Task.CompletedTask; // Before it starts, because it removes itself.
                Task work = CreateAsync(call, stoppingToken);
                _running.TryUpdate(call, work, Task.CompletedTask);
            }

            _failing = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!_failing)
            {
                _failing = true;
                CannotLook(logger, exception);
            }
        }
#pragma warning restore CA1031
    }

    private async Task CreateAsync(Guid call, CancellationToken stoppingToken)
    {
        await Task.Yield();
        using Activity? trace = Traces.Source.StartActivity("nexus.meeting.create");
        trace?.SetTag("nexus.call.id", call);
#pragma warning disable CA1031 // One call must not end the worker. Its deadline ends the call.
        try
        {
            // Saved first: if Nexus stops now, the meeting is not asked for a second time.
            if (await calls.BeginMeetingAsync(call, stoppingToken).ConfigureAwait(false) is var (type, deadline))
            {
                (string? link, CallFailure? failure) = await meety.CreateAsync(type, deadline, stoppingToken).ConfigureAwait(false);
                trace?.SetTag("nexus.outcome", failure?.ToString() ?? "Created");
                string? protectedLink = link is null ? null : links.Protect(call, link);
                await SaveAsync(call, protectedLink, failure ?? CallFailure.Unavailable, deadline, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
        catch (Exception exception)
        {
            Failed(logger, exception, call);
        }
#pragma warning restore CA1031
        finally
        {
            _running.TryRemove(call, out _);
            wakeUp.Wake(); // There is room for another one.
        }
    }

    /// <summary>The meeting exists already, so a database that is busy for a moment must not waste it.</summary>
    private async Task SaveAsync(Guid call, string? protectedLink, CallFailure failure, DateTimeOffset deadline, CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await (protectedLink is null
                    ? calls.MeetingFailedAsync(call, failure, stoppingToken)
                    : calls.MeetingCreatedAsync(call, protectedLink, stoppingToken)).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (exception is ChangeRefusedException or ChangeUncertainException && time.GetUtcNow() < deadline)
            {
                await Task.Delay(Round, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 4100, Level = LogLevel.Warning, Message = "Accepted calls get no meeting at the moment; trying again")]
    private static partial void CannotLook(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4101, Level = LogLevel.Error, Message = "Call {CallId} gets no meeting")]
    private static partial void Failed(ILogger logger, Exception exception, Guid callId);
}
