using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Meety.Nexus.Server.Meetings;

/// <summary>Checks and encrypts the links to meetings.</summary>
public sealed class MeetingLinks(IDataProtectionProvider protection)
{
    private const string Purpose = "Meety.Nexus.MeetingLink";
    private const int MaxLength = 2048;

    /// <summary>The link is readable only together with the ID of its call, so it cannot be moved to
    /// another one.</summary>
    public string Protect(Guid call, string link) => For(call).Protect(link);

    /// <returns><c>null</c> if the key is gone or the text was changed.</returns>
    public string? Unprotect(Guid call, string protectedLink)
    {
        try
        {
            return For(call).Unprotect(protectedLink);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Whether the link leads to the configured Meety. It compares the parts and not the
    /// text: <c>https://meet.example.com.evil.org</c> and <c>https://meet.example.com@evil.org</c>
    /// begin like the right address.</summary>
    public static bool LeadsTo(Uri meety, string? link)
    {
        ArgumentNullException.ThrowIfNull(meety);

        // Browsers leave out some of these characters or read them differently.
        return link is { Length: > 0 and <= MaxLength }
            && link.All(character => character is > ' ' and <= '~' and not '\\')
            && Uri.TryCreate(link, UriKind.Absolute, out Uri? address)
            && address.Scheme == meety.Scheme
            && string.Equals(address.IdnHost, meety.IdnHost, StringComparison.OrdinalIgnoreCase)
            && address.Port == meety.Port
            && address.UserInfo.Length == 0;
    }

    private IDataProtector For(Guid call) => protection.CreateProtector(Purpose, call.ToString());
}
