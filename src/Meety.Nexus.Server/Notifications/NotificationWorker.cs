using System.Diagnostics;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Notifications;

/// <summary>Wakes the worker when calls have changed, so that a new call does not wait for the next round.</summary>
public sealed class NotificationWakeUp : INotifier, IDisposable
{
    private readonly SemaphoreSlim _news = new(0, 1);

    public void Changed(IReadOnlyDictionary<Guid, long> revisions) => Wake();

    public void Uncertain(IReadOnlyCollection<Guid> users) => Wake();

    public void Dispose() => _news.Dispose();

    internal void Wake()
    {
        try
        {
            _news.Release();
        }
        catch (SemaphoreFullException)
        {
            // The worker looks anyway.
        }
    }

    internal Task WaitAsync(TimeSpan atMost, CancellationToken cancellationToken) => _news.WaitAsync(atMost, cancellationToken);
}

/// <summary>Wakes the devices of a recipient that are not listening, once per call and registration while
/// the call still rings, and once more if the recipient has missed it. It only reads calls; the calls do not
/// know about it. The device asks Nexus which of the two it is.
///
/// What has been sent is kept in memory only. If the server starts again while a call rings, a device can be
/// woken a second time for it. The wake carries nothing, so that is harmless.</summary>
public sealed partial class NotificationWorker(
    NotificationService notifications, NotificationProviders providers, NotificationWakeUp wakeUp, DatabaseOwner owner, TimeProvider time,
    ILogger<NotificationWorker> logger) : BackgroundService
{
    private const int MaxAtATime = 8;
    private const int MaxTries = 3;
    private const int PageSize = 200;

    /// <summary>Pages of each kind per round. Live calls are looked at first, so missed ones cannot hold them up.</summary>
    private const int MaxPages = 10;

    /// <summary>Ringing first, then missed.</summary>
    private static readonly bool[] Kinds = [false, true];
    private static readonly TimeSpan Round = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(30);

    private readonly Dictionary<(Guid Call, Guid Binding, long Generation, bool Missed), Attempt> _attempts = [];
    private readonly HashSet<Task> _running = [];
    private readonly Lock _lock = new();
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
            // Stopping.
        }

        Task[] running;
        lock (_lock)
        {
            running = [.. _running];
        }

        await Task.WhenAll(running).ConfigureAwait(false);
    }

    private async Task LookAsync(Ownership ownership, CancellationToken stoppingToken)
    {
#pragma warning disable CA1031 // A database that is away must not end the worker.
        try
        {
            DateTimeOffset now = time.GetUtcNow();
            lock (_lock)
            {
                foreach (var over in _attempts.Where(pair => pair.Value.Keep <= now && !pair.Value.Running).Select(pair => pair.Key).ToList())
                {
                    _attempts.Remove(over);
                }
            }

            foreach (bool missed in Kinds)
            {
                // Rows already sent or waiting are skipped; the pages go on until the free places are taken.
                for (int page = 0; page < MaxPages && Free() > 0; page++)
                {
                    WakePage found = await notifications.WakesAsync(missed, page * PageSize, PageSize, stoppingToken).ConfigureAwait(false);
                    Start(found.Wakes, ownership, stoppingToken);
                    if (!found.More)
                    {
                        break;
                    }
                }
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

    private int Free()
    {
        lock (_lock)
        {
            return MaxAtATime - _running.Count;
        }
    }

    private void Start(List<Wake> wakes, Ownership ownership, CancellationToken stoppingToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_lock)
        {
            foreach (Wake wake in wakes)
            {
                if (_running.Count >= MaxAtATime)
                {
                    break;
                }

                var key = (wake.CallId, wake.BindingId, wake.Generation, wake.Missed);
                if (!_attempts.TryGetValue(key, out Attempt? attempt))
                {
                    attempt = new Attempt();
                    _attempts[key] = attempt;
                }

                // A report of another device can give the call more time; it is still the same call.
                attempt.Keep = wake.Keep > attempt.Keep ? wake.Keep : attempt.Keep;
                if (attempt.Done || attempt.Running || attempt.NotBefore > now)
                {
                    continue;
                }

                attempt.Running = true;
                attempt.Tries++;
                Task sending = SendAsync(wake, attempt, ownership, stoppingToken);
                _running.Add(sending);
                _ = sending.ContinueWith(
                    done =>
                    {
                        lock (_lock)
                        {
                            _running.Remove(done);
                        }
                    },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    private async Task SendAsync(Wake wake, Attempt attempt, Ownership ownership, CancellationToken stoppingToken)
    {
        await Task.Yield();
        using Activity? trace = Traces.Source.StartActivity("nexus.notification.send");
        trace?.SetTag(Traces.CallId, wake.CallId);
        trace?.SetTag("nexus.provider", wake.Provider);
        Delivery delivery = new(DeliveryOutcome.Retry);
#pragma warning disable CA1031 // One device must not end the worker.
        try
        {
            using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, ownership.Lost);
            TimeSpan left = wake.Deadline - time.GetUtcNow();
            if (left <= TimeSpan.FromSeconds(1) || providers.Find(wake.Provider) is not { } provider)
            {
                delivery = new Delivery(DeliveryOutcome.Failed);
                return;
            }

            delivery = await provider.SendAsync(wake.Registration, left, ending.Token).ConfigureAwait(false);
            if (delivery.Outcome == DeliveryOutcome.Gone)
            {
                await notifications.ForgetAsync(wake, ownership, ending.Token).ConfigureAwait(false);
            }
            else if (delivery.Outcome == DeliveryOutcome.Broken && providers.Break(wake.Provider))
            {
                ProviderBroken(logger, wake.Provider);
            }
            else if (delivery.Outcome == DeliveryOutcome.Failed)
            {
                Refused(logger, wake.Provider, delivery.Reason ?? "no reason");
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested || ownership.Lost.IsCancellationRequested)
        {
            delivery = new Delivery(DeliveryOutcome.Failed);
        }
        catch (Exception exception)
        {
            NotSent(logger, exception, wake.Provider);
        }
#pragma warning restore CA1031
        finally
        {
            trace?.SetTag("nexus.outcome", delivery.Outcome.ToString());
            lock (_lock)
            {
                attempt.Running = false;
                // Nexus' own pause grows up to a limit; the service may ask for a longer one, never a shorter.
                TimeSpan pause = TimeSpan.FromTicks(Math.Min(FirstPause.Ticks * attempt.Tries, LongestPause.Ticks));
                if (delivery.RetryAfter > pause)
                {
                    pause = delivery.RetryAfter.Value;
                }

                DateTimeOffset next = time.GetUtcNow() + pause;
                if (delivery.Outcome == DeliveryOutcome.Retry && attempt.Tries < MaxTries && next < wake.Deadline - TimeSpan.FromSeconds(1))
                {
                    attempt.NotBefore = next;
                }
                else
                {
                    attempt.Done = true;
                }
            }
        }
    }

    [LoggerMessage(EventId = 6000, Level = LogLevel.Warning, Message = "Cannot look for devices to wake")]
    private static partial void CannotLook(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 6001, Level = LogLevel.Error, Message = "The provider of notifications {Provider} does not work until the server starts again. Check its settings.")]
    private static partial void ProviderBroken(ILogger logger, string provider);

    [LoggerMessage(EventId = 6002, Level = LogLevel.Warning, Message = "The provider of notifications {Provider} has refused a wake: {Reason}")]
    private static partial void Refused(ILogger logger, string provider, string reason);

    [LoggerMessage(EventId = 6003, Level = LogLevel.Warning, Message = "A wake through {Provider} was not sent")]
    private static partial void NotSent(ILogger logger, Exception exception, string provider);

    /// <summary>Of one registration for one call.</summary>
    private sealed class Attempt
    {
        /// <summary>Forgotten after this, when the call can no longer come back in the same role.</summary>
        public DateTimeOffset Keep { get; set; }

        public int Tries { get; set; }

        public DateTimeOffset NotBefore { get; set; }

        public bool Running { get; set; }

        public bool Done { get; set; }
    }
}
