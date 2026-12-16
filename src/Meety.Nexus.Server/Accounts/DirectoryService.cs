using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

/// <param name="Person">As everybody sees them.</param>
/// <param name="CanBeCalled">Whoever is disabled cannot be called.</param>
public sealed record Contact(Person Person, bool CanBeCalled);

/// <summary>The people whom a user has chosen to find again quickly.</summary>
public sealed class DirectoryService(Changes changes, IDbContextFactory<NexusDbContext> contexts, PresenceService presence)
{
    /// <summary>By name.</summary>
    public async Task<IReadOnlyList<Contact>> ListAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await (
                from entry in database.Directory
                where entry.OwnerId == device.User.Id
                join user in database.Users on entry.UserId equals user.Id
                orderby user.DisplayName, user.LoginKey
                select new Contact(new Person(user.Id, user.LoginName, user.DisplayName, user.Picture), !user.Disabled))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Repeating it changes nothing.</summary>
    /// <returns><c>false</c> if there is nobody to add: the own user, or one that search does not find either.</returns>
    public async Task<bool> AddAsync(SignedInDevice device, Guid user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;

        // Both, so that the other one cannot be deleted in between.
        (bool done, bool mutual) = await changes.RunAsync([me, user], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            if (user == me || !await change.Database.Users.AnyAsync(row => row.Id == user && !row.Disabled, CancellationToken.None).ConfigureAwait(false))
            {
                return (false, false);
            }

            if (!await change.Database.Directory.AnyAsync(row => row.OwnerId == me && row.UserId == user, CancellationToken.None).ConfigureAwait(false))
            {
                change.Database.Directory.Add(new DirectoryEntry { OwnerId = me, UserId = user });
                await change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            }

            return (true, await SavedAsync(change, user, me).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);
        if (mutual)
        {
            presence.Tell(me, user); // From now on they can see each other.
        }

        return done;
    }

    /// <summary>Repeating it changes nothing.</summary>
    public async Task RemoveAsync(SignedInDevice device, Guid user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        Guid me = device.User.Id;
        bool mutual = await changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            if (await change.Database.Directory.Where(row => row.OwnerId == me && row.UserId == user)
                .ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false) == 0)
            {
                return false;
            }

            await change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            return await SavedAsync(change, user, me).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        if (mutual)
        {
            presence.Tell(me, user);
        }
    }

    private static Task<bool> SavedAsync(Change change, Guid owner, Guid user) =>
        change.Database.Directory.AnyAsync(row => row.OwnerId == owner && row.UserId == user, CancellationToken.None);
}
