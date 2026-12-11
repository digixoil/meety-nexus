using System.Linq.Expressions;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Meety.Nexus.Server.Administration;

/// <summary>A user as an operator sees them.</summary>
/// <param name="Id">Never changes.</param>
/// <param name="LoginName">Unique.</param>
/// <param name="DisplayName">What others see.</param>
/// <param name="Disabled">Cannot sign in and cannot be found.</param>
/// <param name="CreatedAt">When the account was made.</param>
/// <param name="Devices">How many are signed in.</param>
/// <param name="Connected">How many of them listen now.</param>
/// <param name="CodeExpiresAt">Of the unused one-time code; <c>null</c> if there is none.</param>
public sealed record UserInfo(
    Guid Id, string LoginName, string DisplayName, bool Disabled, DateTimeOffset CreatedAt, int Devices, int Connected, DateTimeOffset? CodeExpiresAt);

/// <summary>Only what is named changes.</summary>
/// <param name="LoginName">Follows <see cref="Names.LoginKey"/>.</param>
/// <param name="DisplayName">Result of <see cref="Names.Clean"/>.</param>
/// <param name="Disabled">Disabling signs out all devices. Enabling brings none of them back.</param>
public sealed record UserChange(string? LoginName, string? DisplayName, bool? Disabled);

public enum AdministrationOutcome
{
    Done,
    UnknownUser,
    UnknownDevice,
    LoginNameTaken,
    UserDisabled,
}

/// <summary>What operators do with users, their codes and their devices. Every change has the same effects as
/// one by the user: calls end, streams close, others are told.</summary>
public sealed class UserAdministration(
    Changes changes, CallService calls, IDbContextFactory<NexusDbContext> contexts, Subscriptions streams, TimeProvider time)
{
    public const int PageSize = 50;

    /// <param name="text">Part of a name, or <c>null</c> for everybody.</param>
    /// <param name="after">Only users whose login name comes after this one.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>By login name, and whether there are more.</returns>
    public async Task<(IReadOnlyList<UserInfo> Users, bool More)> ListAsync(string? text, string? after, CancellationToken cancellationToken)
    {
        string? pattern = string.IsNullOrWhiteSpace(text) ? null : SearchText.Pattern(text.Trim());
        string? last = after?.ToLowerInvariant();
        List<UserInfo> found = await ReadAsync(
            user => (pattern == null || EF.Functions.ILike(user.DisplayName, pattern, "\\") || EF.Functions.ILike(user.LoginKey, pattern, "\\"))
                && (last == null || string.Compare(user.LoginKey, last) > 0),
            PageSize + 1, cancellationToken).ConfigureAwait(false);
        return ([.. found.Take(PageSize)], found.Count > PageSize);
    }

    public async Task<UserInfo?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        (await ReadAsync(user => user.Id == id, 1, cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    /// <param name="loginName">Complete, in any case.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public async Task<UserInfo?> FindAsync(string loginName, CancellationToken cancellationToken)
    {
        string? key = Names.LoginKey(loginName);
        return (await ReadAsync(user => user.LoginKey == key, 1, cancellationToken).ConfigureAwait(false)).SingleOrDefault();
    }

    /// <param name="actor">Who does it.</param>
    /// <param name="loginName">Follows <see cref="Names.LoginKey"/>.</param>
    /// <param name="displayName">Result of <see cref="Names.Clean"/>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns><c>null</c> if the login name is taken.</returns>
    public async Task<UserInfo?> CreateAsync(Actor actor, string loginName, string displayName, CancellationToken cancellationToken)
    {
        string key = Names.LoginKey(loginName) ?? throw new ArgumentException("Not a login name.", nameof(loginName));
        Guid id = Guid.NewGuid();
        (AdministrationOutcome outcome, DateTimeOffset now) = await UnlessTakenAsync(() => changes.RunAsync([], async change =>
        {
            change.Database.Users.Add(new User { Id = id, LoginName = loginName, LoginKey = key, DisplayName = displayName, CreatedAt = change.Now });
            await change.RecordAsync(actor, AuditAction.CreateUser, id).ConfigureAwait(false);
            return (AdministrationOutcome.Done, change.Now);
        }, cancellationToken), (AdministrationOutcome.LoginNameTaken, default)).ConfigureAwait(false);
        return outcome is AdministrationOutcome.Done ? new UserInfo(id, loginName, displayName, false, now, 0, 0, null) : null;
    }

    public async Task<AdministrationOutcome> ChangeAsync(Actor actor, Guid id, UserChange wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        string? key = wanted.LoginName is null ? null : Names.LoginKey(wanted.LoginName) ?? throw new ArgumentException("Not a login name.", nameof(wanted));
        return await UnlessTakenAsync(
            () => wanted.Disabled is true ? calls.EndingCallOfAsync(id, ApplyAsync, cancellationToken) : changes.RunAsync([id], ApplyAsync, cancellationToken),
            AdministrationOutcome.LoginNameTaken).ConfigureAwait(false);

        async Task<AdministrationOutcome> ApplyAsync(Change change)
        {
            if (await change.Database.Users.SingleOrDefaultAsync(row => row.Id == id, CancellationToken.None).ConfigureAwait(false) is not { } user)
            {
                return AdministrationOutcome.UnknownUser;
            }

            // Their clients show the name.
            Guid[] others = wanted.DisplayName is { } name && name != user.DisplayName ? await WhoSeesAsync(change, id).ConfigureAwait(false) : [];
            (user.LoginName, user.LoginKey) = (wanted.LoginName ?? user.LoginName, key ?? user.LoginKey);
            user.DisplayName = wanted.DisplayName ?? user.DisplayName;
            user.Disabled = wanted.Disabled ?? user.Disabled;
            await change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            if (wanted.Disabled is true)
            {
                await change.SignOutAsync(id, null).ConfigureAwait(false);
            }

            await change.RaiseRevisionsAsync([id, .. others]).ConfigureAwait(false);
            if (wanted.LoginName is not null || wanted.DisplayName is not null)
            {
                await change.RecordAsync(actor, AuditAction.ChangeUser, id).ConfigureAwait(false);
            }

            if (wanted.Disabled is { } disabled)
            {
                await change.RecordAsync(actor, disabled ? AuditAction.DisableUser : AuditAction.EnableUser, id).ConfigureAwait(false);
            }

            return AdministrationOutcome.Done;
        }
    }

    /// <summary>Removes the user with everything that belongs to them. The calls of others stay in their
    /// history, without a name.</summary>
    public async Task<AdministrationOutcome> DeleteAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        return await calls.EndingCallOfAsync(id, async change =>
        {
            NexusDbContext database = change.Database;
            Guid[] others = await WhoSeesAsync(change, id).ConfigureAwait(false);
            await change.SignOutAsync(id, null).ConfigureAwait(false);
            await database.StartRequests.Where(request => request.RecipientId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
            if (await database.Users.Where(user => user.Id == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false) == 0)
            {
                return AdministrationOutcome.UnknownUser;
            }

            await change.RaiseRevisionsAsync(others).ConfigureAwait(false);
            await change.RecordAsync(actor, AuditAction.DeleteUser, id, dangerous: true).ConfigureAwait(false);
            return AdministrationOutcome.Done;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Makes a new code. An earlier one that was not used stops working. Whoever has a code becomes this
    /// user, so an administrator has to have entered the password recently.</summary>
    public async Task<(AdministrationOutcome Outcome, NewCode? Code)> CreateCodeAsync(Actor actor, Guid id, TimeSpan validity, CancellationToken cancellationToken)
    {
        (string code, byte[] hash) = Secrets.NewCodeWithHash();
        return await changes.RunAsync<(AdministrationOutcome, NewCode?)>([id], async change =>
        {
            bool? disabled = await change.Database.Users.Where(user => user.Id == id).Select(user => (bool?)user.Disabled)
                .SingleOrDefaultAsync(CancellationToken.None).ConfigureAwait(false);
            if (disabled is not false)
            {
                return (disabled is null ? AdministrationOutcome.UnknownUser : AdministrationOutcome.UserDisabled, null);
            }

            await change.RecordAsync(actor, AuditAction.CreateCode, id, dangerous: true).ConfigureAwait(false);
            return (AdministrationOutcome.Done, await change.ReplaceCodeAsync(id, code, hash, validity).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Repeating it changes nothing.</summary>
    public Task<AdministrationOutcome> WithdrawCodeAsync(Actor actor, Guid id, CancellationToken cancellationToken) => changes.RunAsync([id], async change =>
    {
        if (!await ExistsAsync(change, id).ConfigureAwait(false))
        {
            return AdministrationOutcome.UnknownUser;
        }

        await change.Database.Codes.Where(code => code.UserId == id).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        await change.RecordAsync(actor, AuditAction.WithdrawCode, id).ConfigureAwait(false);
        return AdministrationOutcome.Done;
    }, cancellationToken);

    /// <summary>Signs out one device, or all.</summary>
    /// <param name="actor">Who does it.</param>
    /// <param name="id">Whose.</param>
    /// <param name="device"><c>null</c> for all.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns>And how many there were.</returns>
    public Task<(AdministrationOutcome Outcome, int Removed)> RemoveDevicesAsync(Actor actor, Guid id, Guid? device, CancellationToken cancellationToken) =>
        changes.RunAsync([id], async change =>
        {
            if (!await ExistsAsync(change, id).ConfigureAwait(false))
            {
                return (AdministrationOutcome.UnknownUser, 0);
            }

            int removed = await change.SignOutAsync(id, device).ConfigureAwait(false);
            if (removed == 0 && device is not null)
            {
                return (AdministrationOutcome.UnknownDevice, 0);
            }

            await change.RecordAsync(
                actor, device is null ? AuditAction.RemoveAllDevices : AuditAction.RemoveDevice, id, device, device is null ? removed : null).ConfigureAwait(false);
            return (AdministrationOutcome.Done, removed);
        }, cancellationToken);

    private static Task<bool> ExistsAsync(Change change, Guid id) =>
        change.Database.Users.AnyAsync(user => user.Id == id, CancellationToken.None);

    /// <summary>Everybody who has calls with this user or has them in the directory. They are locked afterwards.</summary>
    private static async Task<Guid[]> WhoSeesAsync(Change change, Guid id)
    {
        NexusDbContext database = change.Database;
        Guid[] people = await database.Calls.Where(call => call.CallerId == id).Select(call => call.RecipientId)
            .Union(database.Calls.Where(call => call.RecipientId == id).Select(call => call.CallerId))
            .Where(person => person != null).Select(person => person!.Value)
            .Union(database.Directory.Where(entry => entry.UserId == id).Select(entry => entry.OwnerId))
            .ToArrayAsync(CancellationToken.None).ConfigureAwait(false);
        change.RequireLocked(people);
        return people;
    }

    private static async Task<T> UnlessTakenAsync<T>(Func<Task<T>> change, T taken)
    {
        try
        {
            return await change().ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return taken;
        }
    }

    private async Task<List<UserInfo>> ReadAsync(Expression<Func<User, bool>> wanted, int limit, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        Guid[] connected = [.. streams.Devices];
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Users.Where(wanted).OrderBy(user => user.LoginKey).Take(limit)
                .Select(user => new UserInfo(
                    user.Id, user.LoginName, user.DisplayName, user.Disabled, user.CreatedAt,
                    database.Devices.Count(device => device.UserId == user.Id),
                    database.Devices.Count(device => device.UserId == user.Id && connected.Contains(device.Id)),
                    database.Codes.Where(code => code.UserId == user.Id && code.ExpiresAt > now).Select(code => (DateTimeOffset?)code.ExpiresAt).SingleOrDefault()))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
