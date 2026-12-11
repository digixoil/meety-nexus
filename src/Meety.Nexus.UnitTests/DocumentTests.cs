using System.Text.RegularExpressions;

namespace Meety.Nexus.UnitTests;

/// <summary>The documents refer to each other, to pictures and to files.</summary>
public sealed partial class DocumentTests
{
    [Fact]
    public void Links_LeadToSomething()
    {
        string root = Root();
        string[] documents = [.. Directory.GetFiles(root, "*.md"), .. Directory.GetFiles(Path.Combine(root, "doc"), "*.md"),];
        List<string> broken = [];
        foreach (string document in documents)
        {
            string text = CodeBlock().Replace(File.ReadAllText(document), string.Empty);
            foreach (string link in Link().Matches(text).Concat(Picture().Matches(text)).Select(match => match.Groups[1].Value))
            {
                if (link.Contains("://", StringComparison.Ordinal))
                {
                    continue;
                }

                string[] parts = link.Split('#');
                string target = parts[0].Length == 0 ? document : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(document)!, parts[0]));
                bool exists = File.Exists(target) || Directory.Exists(target);
                if (!exists || (parts.Length > 1 && !Headings(target).Contains(parts[1])))
                {
                    broken.Add($"{Path.GetRelativePath(root, document)}: {link}");
                }
            }
        }

        Assert.NotEmpty(documents);
        Assert.Empty(broken);
    }

    /// <summary>The names that GitHub gives to headings.</summary>
    private static IEnumerable<string> Headings(string document) =>
        Heading().Matches(CodeBlock().Replace(File.ReadAllText(document), string.Empty))
            .Select(match => NotInNames().Replace(match.Groups[1].Value.Trim().ToLowerInvariant(), string.Empty).Replace(' ', '-'));

    private static string Root()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "doc", "api")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The tests do not run inside the repository.");
    }

    [GeneratedRegex("^ *```.*?^ *```", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex("<img [^>]*src=\"([^\"]+)\"")]
    private static partial Regex Picture();

    [GeneratedRegex("^#{1,6} (.+)$", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"[^\p{L}\p{N}_\- ]")]
    private static partial Regex NotInNames();
}
