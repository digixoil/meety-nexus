using System.Text.RegularExpressions;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Accounts;

/// <param name="Version">Grows with every change. The values are from this moment or later.</param>
/// <param name="Values">By key.</param>
public sealed record UserSettings(long Version, IReadOnlyDictionary<string, string> Values);

public enum SettingsRefusal
{
    InvalidKey,
    InvalidValue,
    TooMany,
}

/// <summary>What the clients remember for a user, as keys and values. The server only keeps them. So a
/// client can introduce a setting of its own without a new version of the server.</summary>
public sealed partial class SettingsService(Changes changes, IDbContextFactory<NexusDbContext> contexts)
{
    public const int MaxCount = 200;

    public async Task<UserSettings> GetAsync(SignedInDevice device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            return await ReadAsync(database, device.User.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Changes only the named settings, so that clients do not disturb each other. Either all of
    /// them are changed or none.</summary>
    /// <param name="device">Whose settings.</param>
    /// <param name="wanted">New values by key; <c>null</c> removes the setting.</param>
    /// <param name="cancellationToken">Counts until the change begins.</param>
    public async Task<(UserSettings? Settings, SettingsRefusal? Refusal)> ChangeAsync(
        SignedInDevice device, IReadOnlyDictionary<string, string?> wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(wanted);
        if (wanted.Keys.Any(key => !KeyRule().IsMatch(key)))
        {
            return (null, SettingsRefusal.InvalidKey);
        }

        if (wanted.Values.Any(value => value is not null && (value.Length > UserSetting.MaxValueLength || !CanBeStored(value))))
        {
            return (null, SettingsRefusal.InvalidValue);
        }

        Guid me = device.User.Id;
        return await changes.RunAsync<(UserSettings?, SettingsRefusal?)>([me], async change =>
        {
            await change.RequireSignedInAsync(device).ConfigureAwait(false);
            NexusDbContext database = change.Database;
            Dictionary<string, UserSetting> present = await database.UserSettings.Where(row => row.UserId == me)
                .ToDictionaryAsync(row => row.Key, StringComparer.Ordinal, CancellationToken.None).ConfigureAwait(false);
            int count = present.Count;
            foreach ((string key, string? value) in wanted)
            {
                if (!present.TryGetValue(key, out UserSetting? setting))
                {
                    if (value is not null)
                    {
                        database.UserSettings.Add(new UserSetting { UserId = me, Key = key, Value = value });
                        count++;
                    }
                }
                else if (value is null)
                {
                    database.UserSettings.Remove(setting);
                    count--;
                }
                else
                {
                    setting.Value = value;
                }
            }

            if (count > MaxCount && count > present.Count)
            {
                database.ChangeTracker.Clear();
                return (null, SettingsRefusal.TooMany);
            }

            if (await database.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false) > 0)
            {
                await database.Users.Where(user => user.Id == me)
                    .ExecuteUpdateAsync(set => set.SetProperty(user => user.SettingsVersion, user => user.SettingsVersion + 1), CancellationToken.None).ConfigureAwait(false);
                await change.RaiseRevisionsAsync(me).ConfigureAwait(false); // Tells the other devices.
            }

            return (await ReadAsync(database, me, CancellationToken.None).ConfigureAwait(false), null);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<UserSettings> ReadAsync(NexusDbContext database, Guid user, CancellationToken cancellationToken)
    {
        long version = await database.Users.Where(row => row.Id == user).Select(row => row.SettingsVersion).SingleAsync(cancellationToken).ConfigureAwait(false);
        return new UserSettings(version, await database.UserSettings.AsNoTracking().Where(row => row.UserId == user)
            .ToDictionaryAsync(row => row.Key, row => row.Value, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>PostgreSQL stores neither a zero character nor half a character.</summary>
    private static bool CanBeStored(string text)
    {
        for (int at = 0; at < text.Length; at++)
        {
            if (text[at] == '\0' || (char.IsSurrogate(text[at]) && !char.IsSurrogatePair(text, at)))
            {
                return false;
            }

            at += char.IsSurrogate(text[at]) ? 1 : 0;
        }

        return true;
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9._-]{0,63}\z")]
    private static partial Regex KeyRule();
}
