using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

/// <summary>The device was removed, or its user disabled, after the request began.</summary>
public sealed class SignedOutException() : Exception("The device is no longer signed in.");

public static class ActingDevice
{
    /// <summary>Every change by a device checks it again here, with its user locked. So an action was
    /// either finished before the device was removed, or it is refused.</summary>
    /// <exception cref="SignedOutException">Nothing is changed.</exception>
    public static async Task RequireSignedInAsync(this Change change, SignedInDevice device)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(device);
        change.RequireLocked(device.User.Id);
        if (!await change.Database.IsSignedInAsync(device, CancellationToken.None).ConfigureAwait(false))
        {
            throw new SignedOutException();
        }
    }

    internal static Task<bool> IsSignedInAsync(this NexusDbContext database, SignedInDevice device, CancellationToken cancellationToken) =>
        database.Devices
            .Where(row => row.Id == device.DeviceId && row.UserId == device.User.Id)
            .Join(database.Users.Where(user => !user.Disabled), row => row.UserId, user => user.Id, (row, _) => row.Id)
            .AnyAsync(cancellationToken);
}
