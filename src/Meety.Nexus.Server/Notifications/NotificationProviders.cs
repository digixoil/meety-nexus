using System.Text.RegularExpressions;

namespace Meety.Nexus.Server.Notifications;

/// <summary>The providers that are switched on. None is a normal state: then nothing is woken and the routes
/// say so.</summary>
public sealed partial class NotificationProviders
{
    private readonly Dictionary<string, INotificationProvider> _byId = new(StringComparer.Ordinal);
    private readonly HashSet<string> _broken = [];
    private readonly Lock _lock = new();

    public NotificationProviders(IEnumerable<INotificationProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        foreach (INotificationProvider provider in providers)
        {
            if (!IdRule().IsMatch(provider.Id))
            {
                throw new InvalidOperationException($"A provider of notifications has an invalid id: {provider.Id}");
            }

            if (!_byId.TryAdd(provider.Id, provider))
            {
                throw new InvalidOperationException($"Two providers of notifications have the id {provider.Id}.");
            }
        }
    }

    public IEnumerable<INotificationProvider> All => _byId.Values;

    public INotificationProvider? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>The ids of the providers that can be used now.</summary>
    public string[] Working()
    {
        lock (_lock)
        {
            return [.. _byId.Keys.Where(id => !_broken.Contains(id))];
        }
    }

    /// <returns><c>true</c> the first time.</returns>
    public bool Break(string id)
    {
        lock (_lock)
        {
            return _broken.Add(id);
        }
    }

    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    private static partial Regex IdRule();
}
