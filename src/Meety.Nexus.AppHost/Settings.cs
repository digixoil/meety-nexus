using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Meety.Nexus.AppHost;

/// <summary>None of them is used by Meety's stacks (5173, 8080, 7880 to 7882, 17300 to 17302). The
/// dashboard's ports are in the launch profiles.</summary>
internal static class Ports
{
    public const int Web = 5183;
    public const int Admin = 5184;
    public const int AdminServer = 8091;
    public const int Database = 5442;
    public const int Meety = 8180;
    public const int LiveKit = 7980;
    public const int LiveKitTcp = 7981;
    public const int LiveKitUdp = 7982;

    /// <summary>127.0.0.1 instead of localhost: browsers and servers compare addresses exactly.</summary>
    public static string Url(int port) => $"http://127.0.0.1:{Text(port)}";

    public static string Text(int port) => port.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Which Meety the stack uses: an image that it starts, or one that runs already.</summary>
internal sealed record MeetySettings(string Image, string Tag, string? ApiUrl, string? PublicUrl, string? ApiKey)
{
    public bool AlreadyRunning => ApiUrl is not null;

    public static MeetySettings From(IConfigurationSection section)
    {
        string? apiUrl = Address(section, "ApiUrl");
        string? publicUrl = Address(section, "PublicUrl") ?? apiUrl;
        string? apiKey = Text(section, "ApiKey");
        if (apiUrl is not null && apiKey is null)
        {
            throw new InvalidOperationException(
                "Meety:ApiUrl is set, so the stack uses that Meety and needs a key for its integration API: "
                + "dotnet user-secrets --project src/Meety.Nexus.AppHost set Meety:ApiKey <key>");
        }

        return new MeetySettings(
            Text(section, "Image") ?? throw new InvalidOperationException("Meety:Image is missing."),
            Text(section, "Tag") ?? throw new InvalidOperationException("Meety:Tag is missing."),
            apiUrl, publicUrl, apiKey);
    }

    private static string? Text(IConfigurationSection section, string name) =>
        string.IsNullOrWhiteSpace(section[name]) ? null : section[name]!.Trim();

    private static string? Address(IConfigurationSection section, string name)
    {
        if (Text(section, name) is not { } text)
        {
            return null;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out Uri? address) && address.Scheme is "http" or "https"
            ? address.GetLeftPart(UriPartial.Authority)
            : throw new InvalidOperationException($"Meety:{name} must be an address like http://127.0.0.1:8080, not '{text}'.");
    }
}
