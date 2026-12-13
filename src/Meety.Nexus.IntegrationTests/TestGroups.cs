namespace Meety.Nexus.IntegrationTests;

/// <summary>Groups of tests that can be switched off with NEXUS_IT_SKIP, a comma-separated list such as
/// <c>crash,load</c>. Switched-off tests are reported as skipped, with the reason.</summary>
public static class TestGroups
{
    /// <summary>The variable that names the groups to skip.</summary>
    public const string Variable = "NEXUS_IT_SKIP";

    /// <summary>Tests that crash the shared PostgreSQL. After many tests its recovery can take longer than
    /// the tests wait on a slow disk.</summary>
    public static bool Crash => IsOn("crash");

    /// <summary>Tests with many clients at once.</summary>
    public static bool Load => IsOn("load");

    internal static bool IsOn(string group) => !(Environment.GetEnvironmentVariable(Variable) ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Contains(group, StringComparer.OrdinalIgnoreCase);
}
