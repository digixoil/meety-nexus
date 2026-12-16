using System.Text.RegularExpressions;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Accounts;

/// <summary>Which e-mail addresses are accepted. Whether one exists shows only a mail to it.</summary>
public static partial class EmailAddresses
{
    /// <returns>The address without spaces around it, or <c>null</c>.</returns>
    public static string? Clean(string? input)
    {
        string address = (input ?? string.Empty).Trim();
        return address.Length <= User.MaxEmailLength && Address().IsMatch(address) ? address : null;
    }

    /// <summary>The form in which addresses are compared. In theory the part before the @ can differ by upper and
    /// lower case; in practice that would only be a way to look like somebody else.</summary>
    public static string Key(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.ToLowerInvariant();
    }

    [GeneratedRegex(@"\A[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*@([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])\z", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Address();
}
