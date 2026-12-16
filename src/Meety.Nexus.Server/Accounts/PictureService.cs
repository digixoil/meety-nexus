using System.Security.Cryptography;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

/// <param name="Type">For the header of the answer.</param>
/// <param name="Content">The file.</param>
public sealed record PictureFile(string Type, byte[] Content);

/// <summary>The pictures of users.</summary>
public sealed class PictureService(Changes changes, IDbContextFactory<NexusDbContext> contexts)
{
    /// <summary>Enough for 256 x 256 points in good quality.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <param name="user">Whose.</param>
    /// <param name="version">Only this one, so an answer can be kept by the browser.</param>
    /// <param name="cancellationToken">Ends the query.</param>
    public async Task<PictureFile?> FindAsync(Guid user, string version, CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await database.Users.Where(row => row.Id == user && row.Picture == version)
                .Join(database.Pictures, row => row.Id, picture => picture.UserId, (_, picture) => new PictureFile(picture.Type, picture.Content))
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <returns>The version, or <c>null</c> if the file is not accepted.</returns>
    public async Task<string?> SetAsync(SignedInDevice device, byte[] file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(file);
        if (file.Length > MaxBytes || PictureFormat.Of(file) is not { } type)
        {
            return null;
        }

        Guid me = device.User.Id;
        string version = Convert.ToHexStringLower(SHA256.HashData(file))[..Picture.MaxVersionLength];
        await changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            Guid[] others = await change.WhoSeesAsync(me).ConfigureAwait(false);
            if (await change.Database.Pictures.SingleOrDefaultAsync(row => row.UserId == me, CancellationToken.None).ConfigureAwait(false) is { } present)
            {
                (present.Type, present.Content) = (type, file);
            }
            else
            {
                change.Database.Pictures.Add(new Picture { UserId = me, Type = type, Content = file });
            }

            await change.SetPictureVersionAsync(me, version, others).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return version;
    }

    /// <summary>Repeating it changes nothing.</summary>
    public Task RemoveAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        return changes.RunAsync([device.User.Id], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            return await change.RemovePictureAsync(device.User.Id).ConfigureAwait(false);
        }, cancellationToken);
    }
}

public static class PictureChanges
{
    /// <returns><c>false</c> if there was none.</returns>
    public static async Task<bool> RemovePictureAsync(this Change change, Guid user)
    {
        ArgumentNullException.ThrowIfNull(change);
        Guid[] others = await change.WhoSeesAsync(user).ConfigureAwait(false);
        if (await change.Database.Pictures.Where(row => row.UserId == user).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false) == 0)
        {
            return false;
        }

        await change.SetPictureVersionAsync(user, null, others).ConfigureAwait(false);
        return true;
    }

    internal static async Task SetPictureVersionAsync(this Change change, Guid user, string? version, Guid[] others)
    {
        await change.Database.Users.Where(row => row.Id == user)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Picture, version), CancellationToken.None).ConfigureAwait(false);
        await change.RaiseRevisionsAsync([user, .. others]).ConfigureAwait(false);
    }

    /// <summary>Everybody who has calls with this user or has them in the directory: their clients show the name and the
    /// picture. They are locked afterwards.</summary>
    internal static async Task<Guid[]> WhoSeesAsync(this Change change, Guid id)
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
}
