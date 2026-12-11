using System.Text;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Settings under <c>Nexus:Admin</c>.</summary>
public sealed class AdminOptions
{
    public const string SectionName = "Nexus:Admin";

    /// <summary>The socket for commands on this machine. Its folder belongs to the server's user
    /// alone: whoever can open the socket may administer Nexus.</summary>
    public string SocketPath { get; set; } = DefaultSocketPath;

    /// <summary>Address of Nexus Admin as browsers use it, without a path. Empty: there is no Nexus Admin,
    /// and its port is closed.</summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    /// <summary>Where the server listens for Nexus Admin.</summary>
    public string ListenUrl { get; set; } = "http://127.0.0.1:8091";

    private static string DefaultSocketPath =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } folder
            ? Path.Combine(folder, "meety-nexus", "admin.sock")
            : string.Empty;

    /// <returns>The port for Nexus Admin, or <c>null</c> if it is switched off or the setting is wrong.</returns>
    internal int? Port() =>
        !string.IsNullOrWhiteSpace(PublicBaseUrl) && ListenUrl.StartsWith("http://", StringComparison.Ordinal) && Parse(ListenUrl) is { Port: > 0 } address
            ? address.Port
            : null;

    private static BindingAddress? Parse(string address)
    {
        try
        {
            return BindingAddress.Parse(address) is { PathBase: "" } parsed ? parsed : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

public sealed class AdminOptionsValidator(IOptions<NexusOptions> nexus) : IValidateOptions<AdminOptions>
{
    /// <summary>Operating systems allow a little more than 100 bytes.</summary>
    private const int MaxPathBytes = 100;

    private const string Prefix = AdminOptions.SectionName + ":";

    public ValidateOptionsResult Validate(string? name, AdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Problem(options) is { } problem ? ValidateOptionsResult.Fail(problem) : ValidateOptionsResult.Success;
    }

    private string? Problem(AdminOptions options)
    {
        if (!Path.IsPathFullyQualified(options.SocketPath) || Encoding.UTF8.GetByteCount(options.SocketPath) > MaxPathBytes)
        {
            return $"{Prefix}{nameof(AdminOptions.SocketPath)} must be a full path with at most {MaxPathBytes} bytes.";
        }

        if (string.IsNullOrWhiteSpace(options.PublicBaseUrl))
        {
            return null;
        }

        const string Address = Prefix + nameof(AdminOptions.PublicBaseUrl);
        return Origins.Problem(Address, options.PublicBaseUrl)
            ?? (Origins.Of(options.PublicBaseUrl) == Origins.Of(nexus.Value.PublicBaseUrl)
                ? $"{Address} must differ from {NexusOptions.SectionName}:{nameof(NexusOptions.PublicBaseUrl)}: browsers would not keep the two applications apart."
                : options.Port() is null
                    ? $"{Prefix}{nameof(AdminOptions.ListenUrl)} must be an address with a port, like http://127.0.0.1:8091 or http://*:8081."
                    : null);
    }
}
