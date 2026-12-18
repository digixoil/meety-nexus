using Meety.Nexus.Server.Mail;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Meety.Nexus.Server.Accounts;

/// <param name="Email">The confirmed address.</param>
/// <param name="Waiting">The address that a valid code was sent to and that is not confirmed yet.</param>
public sealed record OwnEmail(string? Email, string? Waiting);

public enum EmailOutcome
{
    Done,
    MailOff,
    TooMany,
    CodeNotValid,

    /// <summary>Another user has this address. Told only to somebody who has proved that the mailbox is theirs.</summary>
    Taken,
}

/// <summary>The e-mail addresses of users: confirming, changing and removing them, and the codes to sign in with.</summary>
public sealed partial class EmailService(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, Mailer mailer, EmailMessages messages, EmailLimits limits,
    IOptions<EmailOptions> options, TimeProvider time, ILogger<EmailService> logger)
{
    /// <summary>Users can give an address.</summary>
    public bool IsOn => mailer.IsOn;

    public bool SignInIsOn => mailer.IsOn && options.Value.SignIn;

    private TimeSpan Validity => TimeSpan.FromMinutes(options.Value.CodeMinutes);

    public async Task<OwnEmail> GetAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        DateTimeOffset now = time.GetUtcNow();
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Users.Where(user => user.Id == device.User.Id)
                .Select(user => new OwnEmail(user.Email, database.EmailCodes
                    .Where(code => code.UserId == user.Id && code.Purpose == EmailCodePurpose.Confirm && code.ExpiresAt > now)
                    .Select(code => code.Email).FirstOrDefault()))
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw new SignedOutException();
        }
    }

    /// <summary>Sends a code to the address. The present one stays until the code was entered.</summary>
    /// <param name="device">Whose user wants it.</param>
    /// <param name="email">Result of <see cref="EmailAddresses.Clean"/>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    public async Task<EmailOutcome> RequestAsync(SignedInDevice device, string email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!IsOn)
        {
            return EmailOutcome.MailOff;
        }

        if (!limits.Allows(EmailCodePurpose.Confirm, EmailAddresses.Key(email)))
        {
            return EmailOutcome.TooMany;
        }

        // Before the code from before is replaced: with a full queue it stays as it is.
        using MailPlace? place = mailer.Hold();
        if (place is null)
        {
            return EmailOutcome.TooMany;
        }

        Guid me = device.User.Id;
        (string code, byte[] hash) = Secrets.NewCodeWithHash();
        DateTimeOffset expires = await changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            await change.Database.EmailCodes.Where(row => row.UserId == me && row.Purpose == EmailCodePurpose.Confirm)
                .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            EmailCode added = new()
            {
                CodeHash = hash,
                UserId = me,
                Purpose = EmailCodePurpose.Confirm,
                Email = email,
                CreatedAt = change.Now,
                ExpiresAt = change.Now + Validity,
            };
            change.Database.EmailCodes.Add(added);
            await change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            return added.ExpiresAt;
        }, cancellationToken).ConfigureAwait(false);
        place.Send(messages.Confirm(email, code, options.Value.CodeMinutes, expires));
        return EmailOutcome.Done;
    }

    /// <summary>The address counts from now on.</summary>
    public async Task<EmailOutcome> ConfirmAsync(SignedInDevice device, string? typedCode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (Secrets.HashCode(typedCode) is not { } hash)
        {
            return EmailOutcome.CodeNotValid;
        }

        Guid me = device.User.Id;
        (EmailOutcome Outcome, string? Before) result;
        try
        {
            result = await changes.RunAsync<(EmailOutcome, string?)>([me], async change =>
            {
                await change.RequireSignedInAsync(device).ConfigureAwait(false);
                EmailCode? code = await change.Database.EmailCodes.AsNoTracking()
                    .SingleOrDefaultAsync(row => row.CodeHash == hash && row.UserId == me && row.Purpose == EmailCodePurpose.Confirm, CancellationToken.None).ConfigureAwait(false);
                return code is null || code.ExpiresAt <= change.Now
                    ? (EmailOutcome.CodeNotValid, null)
                    : (EmailOutcome.Done, await change.SetEmailAsync(me, code.Email).ConfigureAwait(false));
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (IsTaken(exception))
        {
            return EmailOutcome.Taken;
        }

        if (result.Outcome is EmailOutcome.Done)
        {
            Changed(logger, device.DeviceId, me);
            TellBefore(result.Before);
        }

        return result.Outcome;
    }

    /// <summary>The user does not want the new address any more. The present one stays.</summary>
    public Task WithdrawAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        return changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            if (await change.Database.EmailCodes.Where(row => row.UserId == me && row.Purpose == EmailCodePurpose.Confirm)
                .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false) > 0)
            {
                await change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>Also a new one that waits. Repeating it changes nothing.</summary>
    public async Task RemoveAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        string? before = await changes.RunAsync([device.User.Id], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            return await change.SetEmailAsync(device.User.Id, null).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        Changed(logger, device.DeviceId, device.User.Id);
        TellBefore(before);
    }

    /// <summary>Tells the owner of the address from before, who perhaps has not changed it.</summary>
    /// <param name="before"><c>null</c> if there was none or it is still the same.</param>
    public void TellBefore(string? before)
    {
        if (before is not null)
        {
            mailer.Send(messages.Changed(before, time.GetUtcNow().AddHours(1)));
        }
    }

    /// <summary>If the address belongs to an active user, sends a code to sign in. Nobody learns whether it does.</summary>
    /// <param name="email">Result of <see cref="EmailAddresses.Clean"/>.</param>
    internal async Task SendSignInCodeAsync(string email)
    {
        string key = EmailAddresses.Key(email);
        if (!SignInIsOn)
        {
            return;
        }

        // With a full queue no code is kept that nobody gets.
        using MailPlace? place = mailer.Hold();
        if (place is null)
        {
            return;
        }

        (string code, byte[] hash) = Secrets.NewCodeWithHash();
        (string Email, DateTimeOffset ExpiresAt)? sent = await changes.RunAsync<(string, DateTimeOffset)?>([], async change =>
        {
            if (await change.Database.Users.AsNoTracking().SingleOrDefaultAsync(row => row.EmailKey == key, CancellationToken.None).ConfigureAwait(false) is not { } user)
            {
                return null;
            }

            change.RequireLocked(user.Id);
            if (user.Disabled)
            {
                return null;
            }

            EmailCode added = new()
            {
                CodeHash = hash,
                UserId = user.Id,
                Purpose = EmailCodePurpose.SignIn,
                Email = user.Email!,
                CreatedAt = change.Now,
                ExpiresAt = change.Now + Validity,
            };
            change.Database.EmailCodes.Add(added);
            return (added.Email, added.ExpiresAt);
        }, CancellationToken.None).ConfigureAwait(false);

        if (sent is { } mail)
        {
            place.Send(messages.SignIn(mail.Email, code, options.Value.CodeMinutes, mail.ExpiresAt));
        }
    }

    internal bool AllowsSignInMail(string email) => limits.Allows(EmailCodePurpose.SignIn, EmailAddresses.Key(email));

    internal static bool IsTaken(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_users_email_key" };

    [LoggerMessage(EventId = 2005, Level = LogLevel.Information, Message = "Device {DeviceId} changed the e-mail address of its user {UserId}")]
    private static partial void Changed(ILogger logger, Guid deviceId, Guid userId);
}

public static class EmailChanges
{
    /// <summary>The user has this address from now on, or none. Open codes stop working: they were sent to the
    /// address from before or ask for another one.</summary>
    /// <returns>The address from before, if it has changed.</returns>
    /// <exception cref="DbUpdateException">Another user has it.</exception>
    public static async Task<string?> SetEmailAsync(this Change change, Guid id, string? email)
    {
        ArgumentNullException.ThrowIfNull(change);
        change.RequireLocked(id);
        User user = await change.Database.Users.SingleAsync(row => row.Id == id, CancellationToken.None).ConfigureAwait(false);
        (string? before, string? keyBefore) = (user.Email, user.EmailKey);
        (user.Email, user.EmailKey) = (email, email is null ? null : EmailAddresses.Key(email));
        await change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        await change.Database.EmailCodes.Where(code => code.UserId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        await change.RaiseRevisionsAsync(id).ConfigureAwait(false);
        return keyBefore == user.EmailKey ? null : before;
    }
}
