using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Calls;

/// <summary>Ends calls whose time is over, also those that passed their deadline while the server was
/// not running. Reading and acting do the same, so nobody depends on this timer being exact. Once an
/// hour it also deletes the calls that nobody may see any more.</summary>
public sealed partial class DeadlineTimer(CallService calls, DatabaseOwner owner, TimeProvider time, ILogger<DeadlineTimer> logger) : BackgroundService
{
    private const int MaxPerRound = 100;
    private static readonly TimeSpan Round = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan BetweenCleanups = TimeSpan.FromHours(1);

    private bool _failing;
    private DateTimeOffset _nextCleanup;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Round);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                if (owner.Current is not null)
                {
                    await EndOverdueCallsAsync(stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. What is left is ended after the next start.
        }
    }

    private async Task EndOverdueCallsAsync(CancellationToken stoppingToken)
    {
        bool failed = false;
#pragma warning disable CA1031 // One call, or a database that is away, must not end the timer.
        try
        {
            foreach (Guid call in await calls.OverdueAsync(MaxPerRound, stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await calls.ApplyDeadlineAsync(call, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed = true;
                    Report(exception);
                }
            }

            if (time.GetUtcNow() >= _nextCleanup)
            {
                await calls.DeleteOldAsync(stoppingToken).ConfigureAwait(false);
                _nextCleanup = time.GetUtcNow() + BetweenCleanups;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failed = true;
            Report(exception);
        }
#pragma warning restore CA1031

        _failing = failed;
    }

    /// <summary>Once, not twice a second.</summary>
    private void Report(Exception exception)
    {
        if (!_failing)
        {
            _failing = true;
            CannotEnd(logger, exception);
        }
    }

    [LoggerMessage(EventId = 3100, Level = LogLevel.Warning, Message = "Calls whose time is over cannot be ended or deleted at the moment; trying again")]
    private static partial void CannotEnd(ILogger logger, Exception exception);
}
