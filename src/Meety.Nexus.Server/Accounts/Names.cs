using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meety.Nexus.Server.Storage;

namespace Meety.Nexus.Server.Accounts;

/// <summary>What people and devices may be called. The reasons never repeat the input.</summary>
public static partial class Names
{
    public const string LoginNameRule = "A login name has 2 to 32 characters: letters a to z, digits, dot, hyphen and underscore. It begins with a letter or digit.";

    /// <summary>The name for the operator and for finding somebody exactly. Upper and lower case are
    /// the same.</summary>
    /// <returns>The form in which login names are compared, or <c>null</c>.</returns>
    public static string? LoginKey(string? loginName) =>
        loginName is not null && LoginName().IsMatch(loginName) ? loginName.ToLowerInvariant() : null;

    /// <summary>Display names and names of devices: trimmed, one form per character, 1 to 64
    /// characters. Control and invisible characters are refused, because they could imitate another
    /// name.</summary>
    /// <returns>The name as it is stored, or <c>null</c>.</returns>
    public static string? Clean(string? input)
    {
        string name;
        try
        {
            name = (input ?? string.Empty).Normalize(NormalizationForm.FormC).Trim();
        }
        catch (ArgumentException)
        {
            return null;
        }

        int length = 0;
        ReadOnlySpan<char> remaining = name;
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out Rune rune, out int consumed) != OperationStatus.Done || !IsAllowed(rune))
            {
                return null;
            }

            length++;
            remaining = remaining[consumed..];
        }

        return length is >= 1 and <= User.MaxNameLength ? name : null;
    }

    private static bool IsAllowed(Rune rune) => Rune.GetUnicodeCategory(rune) switch
    {
        UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator => false,
        UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Surrogate => false,
        // Only the joiners that emoji and some scripts need; not the ones that change the direction.
        UnicodeCategory.Format => rune.Value is 0x200C or 0x200D,
        _ => rune.Value != 0xFFFD, // Text that was already damaged.
    };

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{1,31}\z")]
    private static partial Regex LoginName();
}
