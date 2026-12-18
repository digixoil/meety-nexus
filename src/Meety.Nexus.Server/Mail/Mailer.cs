using System.Threading.Channels;
using Meety.Nexus.Server.Diagnostics;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Mail;

/// <param name="At">When.</param>
/// <param name="Failure">Why.</param>
public sealed record LastMailFailure(DateTimeOffset At, MailFailure Failure);

/// <summary>Delivers mails in the background, so nobody waits for a mail server. The mails are only in memory: they
/// carry codes that live for minutes, and after a restart the person asks for another one.</summary>
public sealed partial class Mailer(
    SmtpDelivery delivery, IOptions<MailOptions> options, TimeProvider time, ILogger<Mailer> logger) : BackgroundService
{
    /// <summary>One mail that has to be repeated must not hold up the others.</summary>
    private const int AtOnce = 4;

    /// <summary>Its size is kept by <see cref="_taken"/>, so that a place can be held before the mail exists.</summary>
    private readonly Channel<MailMessage> _waiting = Channel.CreateUnbounded<MailMessage>();

    /// <summary>Mails that wait, and places that are held.</summary>
    private int _taken;

    /// <summary>At most so many mails wait or have a place held; tests make it smaller.</summary>
    internal int MaxWaiting { get; set; } = 500;

    /// <summary>The pauses before the next attempts; tests shorten them.</summary>
    internal IReadOnlyList<TimeSpan> Pauses { get; set; } = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1)];

    public bool IsOn => options.Value.IsOn;

    /// <summary>Since the start of this server.</summary>
    public DateTimeOffset? LastSentAt { get; private set; }

    /// <summary>Since the start of this server.</summary>
    public LastMailFailure? LastFailure { get; private set; }

    /// <summary>Returns at once.</summary>
    /// <returns><c>false</c> if mail is off or too many are waiting.</returns>
    public bool Send(MailMessage mail)
    {
        using MailPlace? place = Hold();
        place?.Send(mail);
        return place is not null;
    }

    /// <summary>A place for a mail that can only be written after a change is saved: hold it before the change, so
    /// that a full queue refuses before anything has changed.</summary>
    /// <returns><c>null</c> if mail is off or too many are waiting.</returns>
    public MailPlace? Hold()
    {
        if (!IsOn)
        {
            return null;
        }

        if (Interlocked.Increment(ref _taken) <= MaxWaiting)
        {
            return new MailPlace(this);
        }

        Interlocked.Decrement(ref _taken);
        TooMany(logger);
        return null;
    }

    internal void Put(MailMessage mail) => _waiting.Writer.TryWrite(mail);

    internal void Free() => Interlocked.Decrement(ref _taken);

    /// <summary>Delivers one mail now, once, for somebody who waits for the result.</summary>
    public async Task<MailFailure?> TryNowAsync(MailMessage mail, CancellationToken cancellationToken)
    {
        MailFailure? failure = await delivery.DeliverAsync(mail, cancellationToken).ConfigureAwait(false);
        Note(failure);
        return failure;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        IsOn ? Task.WhenAll(Enumerable.Range(0, AtOnce).Select(_ => DeliverAllAsync(stoppingToken))) : Task.CompletedTask;

    private async Task DeliverAllAsync(CancellationToken stopping)
    {
        try
        {
            await foreach (MailMessage mail in _waiting.Reader.ReadAllAsync(stopping).ConfigureAwait(false))
            {
                Free();
#pragma warning disable CA1031 // One strange mail must not stop the others.
                try
                {
                    await DeliverPatientlyAsync(mail, stopping).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    Unexpected(logger, exception.GetType().Name); // The text of the exception could contain the address.
                }
#pragma warning restore CA1031
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    private async Task DeliverPatientlyAsync(MailMessage mail, CancellationToken stopping)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (mail.ExpiresAt <= time.GetUtcNow())
            {
                return;
            }

            MailFailure? failure = await delivery.DeliverAsync(mail, stopping).ConfigureAwait(false);
            Note(failure);
            if (failure is null or MailFailure.Refused || attempt >= Pauses.Count)
            {
                return;
            }

            await Task.Delay(Pauses[attempt], stopping).ConfigureAwait(false);
        }
    }

    private void Note(MailFailure? failure)
    {
        Metrics.Mails.Add(1, new KeyValuePair<string, object?>("outcome", failure?.ToString() ?? "Sent"));
        if (failure is { } reason)
        {
            LastFailure = new LastMailFailure(time.GetUtcNow(), reason);
            NotDelivered(logger, reason);
        }
        else
        {
            LastSentAt = time.GetUtcNow();
        }
    }

    [LoggerMessage(EventId = 5000, Level = LogLevel.Warning, Message = "A mail was not delivered: {Reason}")]
    private static partial void NotDelivered(ILogger logger, MailFailure reason);

    [LoggerMessage(EventId = 5001, Level = LogLevel.Warning, Message = "Too many mails are waiting for the mail server. A new one was dropped")]
    private static partial void TooMany(ILogger logger);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Error, Message = "A mail was dropped because of {Problem}")]
    private static partial void Unexpected(ILogger logger, string problem);
}

/// <summary>A held place in the queue of <see cref="Mailer"/>. Disposing it without a mail gives it back.</summary>
public sealed class MailPlace : IDisposable
{
    private Mailer? _mailer;

    internal MailPlace(Mailer mailer) => _mailer = mailer;

    /// <summary>Once.</summary>
    public void Send(MailMessage mail)
    {
        Mailer mailer = Interlocked.Exchange(ref _mailer, null) ?? throw new InvalidOperationException("The place is used.");
        mailer.Put(mail);
    }

    public void Dispose() => Interlocked.Exchange(ref _mailer, null)?.Free();
}
