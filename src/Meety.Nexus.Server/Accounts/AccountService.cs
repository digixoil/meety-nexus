using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Meety.Nexus.Server.Accounts;

/// <summary>A user as others may see it.</summary>
public sealed record Person(Guid Id, string LoginName, string DisplayName);

/// <summary>The device that sends a request, and its user.</summary>
public sealed record SignedInDevice(Guid DeviceId, string DeviceName, Person User);

/// <summary>A device that has just signed in. The token is given out only here.</summary>
public sealed record Enrolment(SignedInDevice Device, string Token);

/// <summary>A new one-time code. The code is given out only here.</summary>
public sealed record NewCode(string Code, DateTimeOffset ExpiresAt);

public enum CodeRefusal
{
    UnknownUser,
    UserDisabled,
}

/// <summary>Users, their codes and devices. It does not know who asks.</summary>
public sealed partial class AccountService(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, ILogger<AccountService> logger)
{
    public const int MinSearchLength = 2;
    public const int MaxSearchResults = 20;

    /// <param name="loginName">Follows <see cref="Names.LoginKey"/>.</param>
    /// <param name="displayName">Result of <see cref="Names.Clean"/>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns><c>null</c> if the login name is taken.</returns>
    public async Task<Person?> CreateUserAsync(string loginName, string displayName, CancellationToken cancellationToken)
    {
        string key = Names.LoginKey(loginName) ?? throw new ArgumentException("Not a login name.", nameof(loginName));
        Guid id = Guid.NewGuid();
        try
        {
            await changes.RunAsync([], change =>
            {
                change.Database.Users.Add(new User
                {
                    Id = id,
                    LoginName = loginName,
                    LoginKey = key,
                    DisplayName = displayName,
                    CreatedAt = change.Now,
                });
                return Task.FromResult(true);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return null;
        }

        UserCreated(logger, id);
        return new Person(id, loginName, displayName);
    }

    public async Task<Person?> FindUserAsync(string loginName, CancellationToken cancellationToken)
    {
        string? key = Names.LoginKey(loginName);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Users
                .Where(user => user.LoginKey == key)
                .Select(user => new Person(user.Id, user.LoginName, user.DisplayName))
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Makes a new code. An earlier one that was not used stops working.</summary>
    /// <param name="userId">Who can sign in with it.</param>
    /// <param name="validity">From now on.</param>
    /// <param name="device">The user's device that asks, or <c>null</c> for the operator.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    public async Task<(NewCode? Code, CodeRefusal? Refusal)> CreateCodeAsync(
        Guid userId, TimeSpan validity, SignedInDevice? device, CancellationToken cancellationToken)
    {
        string code = Secrets.NewCode();
        byte[] hash = Secrets.HashCode(code)!;
        (NewCode? Code, CodeRefusal? Refusal) result = await changes.RunAsync<(NewCode?, CodeRefusal?)>([userId], async change =>
        {
            if (device is not null)
            {
                await change.RequireSignedInAsync(device).ConfigureAwait(false);
            }

            User? user = await change.Database.Users.SingleOrDefaultAsync(row => row.Id == userId, CancellationToken.None).ConfigureAwait(false);
            if (user is null or { Disabled: true })
            {
                return (null, user is null ? CodeRefusal.UnknownUser : CodeRefusal.UserDisabled);
            }

            DateTimeOffset expires = change.Now + validity;
            EnrolmentCode? unused = await change.Database.Codes.SingleOrDefaultAsync(row => row.UserId == userId, CancellationToken.None).ConfigureAwait(false);
            if (unused is null)
            {
                change.Database.Codes.Add(new EnrolmentCode { UserId = userId, CodeHash = hash, ExpiresAt = expires });
            }
            else
            {
                unused.CodeHash = hash;
                unused.ExpiresAt = expires;
            }

            return (new NewCode(code, expires), null);
        }, cancellationToken).ConfigureAwait(false);

        if (result.Refusal is null)
        {
            CodeCreated(logger, userId);
        }

        return result;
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
        string pattern = $"%{text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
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

    [LoggerMessage(EventId = 2000, Level = LogLevel.Information, Message = "User {UserId} created")]
    private static partial void UserCreated(ILogger logger, Guid userId);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "One-time code created for user {UserId}")]
    private static partial void CodeCreated(ILogger logger, Guid userId);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Information, Message = "Device {DeviceId} signed in for user {UserId}")]
    private static partial void DeviceEnrolled(ILogger logger, Guid deviceId, Guid userId);
}
