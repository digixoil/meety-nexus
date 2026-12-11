using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.Server.Storage;

/// <summary>Keeps the encryption keys of the framework in the database, so that a backup contains all
/// that is needed. The framework creates keys whenever it needs one. They are written like every other
/// change, because only the owner may write.</summary>
internal sealed class ProtectionKeyStore(IDbContextFactory<NexusDbContext> contexts, Changes changes) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using NexusDbContext database = contexts.CreateDbContext();
        return [.. database.DataProtectionKeys.AsNoTracking().Select(key => key.Xml).AsEnumerable().OfType<string>().Select(XElement.Parse)];
    }

    /// <summary>The framework asks for this about every three months, and not asynchronously.</summary>
    public void StoreElement(XElement element, string friendlyName) => changes.RunAsync(
        [],
        change =>
        {
            change.Database.DataProtectionKeys.Add(new DataProtectionKey { FriendlyName = friendlyName, Xml = element.ToString(SaveOptions.DisableFormatting) });
            return Task.FromResult(true);
        },
        CancellationToken.None).GetAwaiter().GetResult();
}

/// <summary>Encrypts with the keys of the database that this server owns now. After every takeover the
/// keys are read anew: a restored database may not have the newest one, and what is encrypted with it
/// could not be read after the next start. The framework alone would go on with the old keys while it
/// reads the new ones.</summary>
public sealed class ProtectionKeys(IDbContextFactory<NexusDbContext> contexts, Changes changes, DatabaseOwner owner, ILoggerFactory logs)
    : IDataProtectionProvider, IDisposable
{
    private readonly Lock _lock = new();
    private ServiceProvider? _keys;
    private Ownership? _readUnder;

    /// <summary>Do not keep the result: it stays with the keys of this moment.</summary>
    public IDataProtector CreateProtector(string purpose)
    {
        lock (_lock)
        {
            Ownership? now = owner.Current;
            if (_keys is null || (now is not null && now != _readUnder))
            {
                _keys?.Dispose();
                (_keys, _readUnder) = (Read(), now);
            }

            return _keys.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose);
        }
    }

    /// <summary>Deletes all keys. The framework makes a new one when it needs it. What was encrypted before
    /// cannot be read any more.</summary>
    /// <param name="record">Runs in the same change.</param>
    public async Task RenewAsync(Func<Change, Task> record)
    {
        await changes.RunAsync([], async change =>
        {
            await record(change).ConfigureAwait(false);
            return await change.Database.DataProtectionKeys.ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false);
        }, CancellationToken.None).ConfigureAwait(false);
        lock (_lock)
        {
            _keys?.Dispose();
            _keys = null;
        }
    }

    public void Dispose() => _keys?.Dispose();

    private ServiceProvider Read()
    {
        ServiceCollection services = new();
        services.AddSingleton(logs);
        services.AddDataProtection().SetApplicationName("meety-nexus")
            .AddKeyManagementOptions(options => options.XmlRepository = new ProtectionKeyStore(contexts, changes));
        return services.BuildServiceProvider();
    }
}
