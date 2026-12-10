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
        bool signedIn = await change.Database.Devices
            .Where(row => row.Id == device.DeviceId && row.UserId == device.User.Id)
            .Join(change.Database.Users.Where(user => !user.Disabled), row => row.UserId, user => user.Id, (row, _) => row.Id)
            .AnyAsync(CancellationToken.None).ConfigureAwait(false);
        if (!signedIn)
        {
            throw new SignedOutException();
        }
    }
}
