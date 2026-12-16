using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

/// <summary>A user as others may see it.</summary>
/// <param name="Id">Never changes.</param>
/// <param name="LoginName">Unique.</param>
/// <param name="DisplayName">For people to read.</param>
/// <param name="Picture">The version of the picture, to fetch it with; <c>null</c> if there is none.</param>
public sealed record Person(Guid Id, string LoginName, string DisplayName, string? Picture);

/// <summary>The device that sends a request, and its user.</summary>
public sealed record SignedInDevice(Guid DeviceId, string DeviceName, Person User);

/// <summary>A device that has just signed in. The token is given out only here.</summary>
public sealed record Enrolment(SignedInDevice Device, string Token);

/// <summary>A new one-time code. The code is given out only here.</summary>
public sealed record NewCode(string Code, DateTimeOffset ExpiresAt);

/// <summary>Signing in, and finding others.</summary>
public sealed partial class AccountService(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, EmailService emails, ILogger<AccountService> logger)
{
    public const int MinSearchLength = 2;
    public const int MaxSearchResults = 20;

    /// <summary>Makes a new code for another device. An earlier one that was not used stops working.</summary>
    /// <param name="device">The device that asks. The code is for its user.</param>
    /// <param name="validity">From now on.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    public async Task<NewCode> CreateCodeAsync(SignedInDevice device, TimeSpan validity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        (string code, byte[] hash) = Secrets.NewCodeWithHash();
        NewCode created = await changes.RunAsync([device.User.Id], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            return await change.ReplaceCodeAsync(device.User.Id, code, hash, validity).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        CodeCreated(logger, device.DeviceId, device.User.Id);
        return created;
    }

    /// <summary>Uses a code to sign in a device.</summary>
    /// <param name="typedCode">As the person typed it.</param>
    /// <param name="deviceName">Result of <see cref="Names.Clean"/>.</param>
    /// <param name="chosenToken">A token that the program has made itself, accepted by <see cref="Secrets.HashToken"/>. If the answer
    /// is lost, the same request again gives the same device: only who was here the first time knows the token.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns><c>null</c> if the code is unknown, used, replaced or too old. Which of these it was
    /// is not told to anybody.</returns>
    public async Task<Enrolment?> EnrolAsync(string? typedCode, string deviceName, string? chosenToken, CancellationToken cancellationToken)
    {
        if (Secrets.HashCode(typedCode) is not { } hash)
        {
            return null;
        }

        string token = chosenToken ?? Secrets.NewToken();
        byte[] tokenHash = Secrets.HashToken(token) ?? throw new ArgumentException("Not a token.", nameof(chosenToken));
        Guid deviceId = Guid.NewGuid();
        Enrolment? enrolment = await changes.RunAsync([], async change =>
        {
            if (chosenToken is not null && await FindRepeatedAsync(change, tokenHash).ConfigureAwait(false) is { } repeated)
            {
                return new Enrolment(repeated, token);
            }

            // Finds out whose code it is, then begins again with that user locked. Of two devices
            // with the same code the second finds nothing any more.
            if (await FindCodeAsync(change.Database, hash).ConfigureAwait(false) is not { } code)
            {
                return null;
            }

            change.RequireLocked(code.User);
            User user = await change.Database.Users.SingleAsync(row => row.Id == code.User, CancellationToken.None).ConfigureAwait(false);
            if (code.ExpiresAt <= change.Now || user.Disabled)
            {
                return null;
            }

            if (code.ByEmail)
            {
                // Several can have been sent. One is enough.
                await change.Database.EmailCodes.Where(row => row.UserId == user.Id && row.Purpose == EmailCodePurpose.SignIn)
                    .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await change.Database.Codes.Where(row => row.UserId == user.Id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            }

            change.Database.Devices.Add(new Device
            {
                Id = deviceId,
                UserId = user.Id,
                Name = deviceName,
                TokenHash = tokenHash,
                EnrolledAt = change.Now,
                LastContactAt = change.Now,
            });
            if (await change.Database.Devices.AnyAsync(row => row.UserId == user.Id, CancellationToken.None).ConfigureAwait(false))
            {
                await change.RaiseRevisionsAsync(user.Id).ConfigureAwait(false); // The other devices show a list.
            }

            return new Enrolment(new SignedInDevice(deviceId, deviceName, new Person(user.Id, user.LoginName, user.DisplayName, user.Picture)), token);
        }, cancellationToken).ConfigureAwait(false);

        if (enrolment is not null)
        {
            DeviceEnrolled(logger, enrolment.Device.DeviceId, enrolment.Device.User.Id);
        }

        return enrolment;
    }

    /// <returns><c>null</c> if the token belongs to no device.</returns>
    public async Task<SignedInDevice?> FindDeviceAsync(string token, CancellationToken cancellationToken)
    {
        if (Secrets.HashToken(token) is not { } hash)
        {
            return null;
        }

        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Devices
                .Where(device => device.TokenHash == hash)
                .Join(database.Users.Where(user => !user.Disabled), device => device.UserId, user => user.Id,
                    (device, user) => new SignedInDevice(device.Id, device.Name, new Person(user.Id, user.LoginName, user.DisplayName, user.Picture)))
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Checks a device again that was found earlier in the same request.</summary>
    /// <exception cref="SignedOutException">It was removed meanwhile, or its user disabled.</exception>
    public async Task RequireSignedInAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            if (!await database.IsSignedInAsync(device, cancellationToken).ConfigureAwait(false))
            {
                throw new SignedOutException();
            }
        }
    }

    /// <summary>Everybody can find everybody. A narrower rule would belong here.</summary>
    /// <param name="searcher">Is not in the result.</param>
    /// <param name="text">Part of a display name or login name.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public async Task<IReadOnlyList<Person>> SearchAsync(Guid searcher, string text, CancellationToken cancellationToken)
    {
        string pattern = SearchText.Pattern(text);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Users
                .Where(user => !user.Disabled && user.Id != searcher
                    && (EF.Functions.ILike(user.DisplayName, pattern, "\\") || EF.Functions.ILike(user.LoginKey, pattern, "\\")))
                .OrderBy(user => user.DisplayName).ThenBy(user => user.LoginKey)
                .Take(MaxSearchResults)
                .Select(user => new Person(user.Id, user.LoginName, user.DisplayName, user.Picture))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The code of an administrator or an own device, or one that was sent by e-mail.</summary>
    private async Task<(Guid User, DateTimeOffset ExpiresAt, bool ByEmail)?> FindCodeAsync(NexusDbContext database, byte[] hash)
    {
        if (await database.Codes.AsNoTracking().SingleOrDefaultAsync(row => row.CodeHash == hash, CancellationToken.None).ConfigureAwait(false) is { } code)
        {
            return (code.UserId, code.ExpiresAt, false);
        }

        return emails.SignInIsOn
            && await database.EmailCodes.AsNoTracking()
                .SingleOrDefaultAsync(row => row.CodeHash == hash && row.Purpose == EmailCodePurpose.SignIn, CancellationToken.None).ConfigureAwait(false) is { } sent
            ? (sent.UserId, sent.ExpiresAt, true)
            : null;
    }

    /// <summary>The device that has signed in with this token before.</summary>
    private static async Task<SignedInDevice?> FindRepeatedAsync(Change change, byte[] tokenHash)
    {
        if (await change.Database.Devices.AsNoTracking().SingleOrDefaultAsync(row => row.TokenHash == tokenHash, CancellationToken.None).ConfigureAwait(false) is not { } device)
        {
            return null;
        }

        change.RequireLocked(device.UserId);
        User user = await change.Database.Users.AsNoTracking().SingleAsync(row => row.Id == device.UserId, CancellationToken.None).ConfigureAwait(false);
        return user.Disabled ? null : new SignedInDevice(device.Id, device.Name, new Person(user.Id, user.LoginName, user.DisplayName, user.Picture));
    }

    [LoggerMessage(EventId = 2004, Level = LogLevel.Information, Message = "Device {DeviceId} created a one-time code for its user {UserId}")]
    private static partial void CodeCreated(ILogger logger, Guid deviceId, Guid userId);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Information, Message = "Device {DeviceId} signed in for user {UserId}")]
    private static partial void DeviceEnrolled(ILogger logger, Guid deviceId, Guid userId);
}
