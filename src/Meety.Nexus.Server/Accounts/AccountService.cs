using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

/// <summary>A user as others may see it.</summary>
public sealed record Person(Guid Id, string LoginName, string DisplayName);

/// <summary>The device that sends a request, and its user.</summary>
public sealed record SignedInDevice(Guid DeviceId, string DeviceName, Person User);

/// <summary>A device that has just signed in. The token is given out only here.</summary>
public sealed record Enrolment(SignedInDevice Device, string Token);

/// <summary>A new one-time code. The code is given out only here.</summary>
public sealed record NewCode(string Code, DateTimeOffset ExpiresAt);

/// <summary>Signing in, and finding others.</summary>
public sealed partial class AccountService(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, ILogger<AccountService> logger)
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
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns><c>null</c> if the code is unknown, used, replaced or too old. Which of these it was
    /// is not told to anybody.</returns>
    public async Task<Enrolment?> EnrolAsync(string? typedCode, string deviceName, CancellationToken cancellationToken)
    {
        if (Secrets.HashCode(typedCode) is not { } hash)
        {
            return null;
        }

        string token = Secrets.NewToken();
        byte[] tokenHash = Secrets.HashToken(token)!;
        Guid deviceId = Guid.NewGuid();
        Enrolment? enrolment = await changes.RunAsync([], async change =>
        {
            // Finds out whose code it is, then begins again with that user locked. Of two devices
            // with the same code the second finds nothing any more.
            EnrolmentCode? code = await change.Database.Codes.SingleOrDefaultAsync(row => row.CodeHash == hash, CancellationToken.None).ConfigureAwait(false);
            if (code is null)
            {
                return null;
            }

            change.RequireLocked(code.UserId);
            User user = await change.Database.Users.SingleAsync(row => row.Id == code.UserId, CancellationToken.None).ConfigureAwait(false);
            if (code.ExpiresAt <= change.Now || user.Disabled)
            {
                return null;
            }

            change.Database.Codes.Remove(code);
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

            return new Enrolment(new SignedInDevice(deviceId, deviceName, new Person(user.Id, user.LoginName, user.DisplayName)), token);
        }, cancellationToken).ConfigureAwait(false);

        if (enrolment is not null)
        {
            DeviceEnrolled(logger, deviceId, enrolment.Device.User.Id);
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
                    (device, user) => new SignedInDevice(device.Id, device.Name, new Person(user.Id, user.LoginName, user.DisplayName)))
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
                .Select(user => new Person(user.Id, user.LoginName, user.DisplayName))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 2004, Level = LogLevel.Information, Message = "Device {DeviceId} created a one-time code for its user {UserId}")]
    private static partial void CodeCreated(ILogger logger, Guid deviceId, Guid userId);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Information, Message = "Device {DeviceId} signed in for user {UserId}")]
    private static partial void DeviceEnrolled(ILogger logger, Guid deviceId, Guid userId);
}
