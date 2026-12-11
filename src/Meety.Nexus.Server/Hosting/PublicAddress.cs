using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Settings directly under <c>Nexus</c>.</summary>
public sealed class NexusOptions
{
    public const string SectionName = "Nexus";

    /// <summary>Address of the communication client as browsers use it, without a path.</summary>
    public string PublicBaseUrl { get; set; } = string.Empty;
}

public sealed class NexusOptionsValidator : IValidateOptions<NexusOptions>
{
    private const string Setting = NexusOptions.SectionName + ":" + nameof(NexusOptions.PublicBaseUrl);

    public ValidateOptionsResult Validate(string? name, NexusOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.PublicBaseUrl))
        {
            return ValidateOptionsResult.Fail($"{Setting} is missing.");
        }

        if (!Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out Uri? address)
            || address.Scheme is not ("http" or "https")
            || address.PathAndQuery != "/" || address.Fragment.Length > 0 || address.UserInfo.Length > 0)
        {
            return ValidateOptionsResult.Fail($"{Setting} must be an address without a path, like https://nexus.example.com.");
        }

        // Browsers keep the sign-in only on HTTPS and on this machine.
        return address.Scheme == "https" || address.IsLoopback
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"{Setting} must use https, except on this machine (127.0.0.1 or localhost).");
    }
}

/// <summary>The address in the form in which browsers name it as the origin of a request.</summary>
public sealed class PublicAddress(IOptions<NexusOptions> options)
{
    public string Origin { get; } = OriginOf(new Uri(options.Value.PublicBaseUrl));

    /// <summary>Opens the communication client with the code filled in. Browsers do not send the part after #
    /// to servers.</summary>
    public string SignInLink(string code) => $"{Origin}/#code={code}";

    private static string OriginOf(Uri address)
    {
        string host = address.HostNameType == UriHostNameType.IPv6 ? address.Host : address.IdnHost;
        return address.IsDefaultPort ? $"{address.Scheme}://{host}" : $"{address.Scheme}://{host}:{address.Port}";
    }
}
