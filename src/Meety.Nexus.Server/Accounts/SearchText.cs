namespace Meety.Nexus.Server.Accounts;

public static class SearchText
{
    /// <summary>For <c>ILIKE</c> with a backslash as escape character: the text stands somewhere in the name,
    /// and its own signs mean nothing special.</summary>
    public static string Pattern(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return $"%{text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
    }
}
