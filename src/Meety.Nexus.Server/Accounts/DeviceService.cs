using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

/// <param name="Id">The device.</param>
/// <param name="Name">Chosen by the user.</param>
/// <param name="EnrolledAt">When it signed in.</param>
/// <param name="LastContactAt">Can be up to an hour older than the truth.</param>
/// <param name="Connected">It listens now and can be called.</param>
public sealed record DeviceInfo(Guid Id, string Name, DateTimeOffset EnrolledAt, DateTimeOffset LastContactAt, bool Connected);

/// <summary>The devices in which users are signed in.</summary>
public sealed partial class DeviceService(
    Changes changes, IDbContextFactory<NexusDbContext> contexts, Subscriptions streams, ILogger<DeviceService> logger)
{
    /// <summary>The newest first.</summary>
    public async Task<IReadOnlyList<DeviceInfo>> ListAsync(Guid user, CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            List<Device> devices = await database.Devices.AsNoTracking().Where(device => device.UserId == user)
                .OrderByDescending(device => device.EnrolledAt).ThenBy(device => device.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            IReadOnlySet<Guid> connected = streams.Devices;
            return [.. devices.Select(device => new DeviceInfo(
                device.Id, device.Name, device.EnrolledAt, device.LastContactAt, connected.Contains(device.Id)))];
        }
    }

    /// <param name="acting">The device that asks. It can rename every device of its user.</param>
    /// <param name="device">Which one.</param>
    /// <param name="name">Result of <see cref="Names.Clean"/>.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns><c>false</c> if the user has no such device.</returns>
    public Task<bool> RenameAsync(SignedInDevice acting, Guid device, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(acting);
        Guid me = acting.User.Id;
        return changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(acting).ConfigureAwait(false);
            if (await change.Database.Devices.SingleOrDefaultAsync(row => row.Id == device && row.UserId == me, CancellationToken.None).ConfigureAwait(false) is not { } found)
            {
                return false;
            }

            found.Name = name;
            if (await change.Database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false) > 0)
            {
                await change.RaiseRevisionsAsync(me).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>Signs a device out. A call goes on for the user, but the device gets no link to its meeting
    /// any more. See <see cref="Change.SignOutAsync"/>.</summary>
    /// <param name="acting">The device that asks. It can remove every device of its user, also itself.</param>
    /// <param name="device">Which one.</param>
    /// <param name="cancellationToken">See <see cref="Changes.RunAsync"/>.</param>
    /// <returns><c>false</c> if the user has no such device.</returns>
    public async Task<bool> RemoveAsync(SignedInDevice acting, Guid device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(acting);
        Guid me = acting.User.Id;
        bool removed = await changes.RunAsync([me], async change =>
        {
            await change.RequireSignedInAsync(acting).ConfigureAwait(false);
            return await change.SignOutAsync(me, device).ConfigureAwait(false) > 0;
        }, cancellationToken).ConfigureAwait(false);
        if (removed)
        {
            DeviceRemoved(logger, device, me);
        }

        return removed;
    }

    [LoggerMessage(EventId = 2003, Level = LogLevel.Information, Message = "Device {DeviceId} of user {UserId} removed")]
    private static partial void DeviceRemoved(ILogger logger, Guid deviceId, Guid userId);
}
