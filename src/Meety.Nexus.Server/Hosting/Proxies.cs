using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using IPNetwork = System.Net.IPNetwork;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Settings under <c>Nexus:Proxy</c>.</summary>
public sealed class ProxyOptions
{
    public const string SectionName = "Nexus:Proxy";

    /// <summary>Networks of the reverse proxies, like 172.19.0.0/16. Only they may say from which address a
    /// request really comes (<c>X-Forwarded-For</c>).</summary>
    public IList<string> TrustedNetworks { get; } = [];

    /// <returns>The networks, or <c>null</c> for one that is none. Empty values count as missing.</returns>
    internal IEnumerable<IPNetwork?> Networks() => TrustedNetworks
        .Where(network => !string.IsNullOrWhiteSpace(network))
        .Select(network => IPNetwork.TryParse(network.Trim(), out IPNetwork parsed) ? parsed : (IPNetwork?)null);
}

public sealed class ProxyOptionsValidator : IValidateOptions<ProxyOptions>
{
    public ValidateOptionsResult Validate(string? name, ProxyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Networks().Any(network => network is null or { PrefixLength: 0 })
            ? ValidateOptionsResult.Fail($"{ProxyOptions.SectionName}:{nameof(ProxyOptions.TrustedNetworks)} must contain networks like 172.19.0.0/16, and not all addresses.")
            : ValidateOptionsResult.Success;
    }
}

internal static class Proxies
{
    /// <summary>The address matters for the limits of signing in. Nothing else that a proxy says is used: the
    /// addresses of the two applications are settings.</summary>
    public static void UseTrustedProxies(this WebApplication app)
    {
        ForwardedHeadersOptions forwarded = new() { ForwardedHeaders = ForwardedHeaders.XForwardedFor, ForwardLimit = null };
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();

        // Not validated yet: wrong settings stop the server later, with a message.
        ProxyOptions options = app.Configuration.GetSection(ProxyOptions.SectionName).Get<ProxyOptions>() ?? new ProxyOptions();
        foreach (IPNetwork network in options.Networks().OfType<IPNetwork>())
        {
            forwarded.KnownIPNetworks.Add(network);
        }

        // Without any network the framework would believe everybody.
        if (forwarded.KnownIPNetworks.Count > 0)
        {
            app.UseWhen(context => context.Entrance() != Entrance.Local, ports => ports.UseForwardedHeaders(forwarded));
        }
    }
}
