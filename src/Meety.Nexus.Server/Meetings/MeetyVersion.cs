namespace Meety.Nexus.Server.Meetings;

/// <summary>Which Meety this Nexus needs. An older one is reported, not refused: during an update the two may
/// differ for a while, and calls still work in part.</summary>
public static class MeetyVersion
{
    /// <summary>The first one with media credentials. The same first two numbers as Nexus, see the deployment guide.</summary>
    public const string Oldest = "0.4.0";

    private static readonly Version s_oldest = Version.Parse(Oldest);

    /// <returns><c>false</c> also if the version is unknown or not a number: nothing is claimed then.</returns>
    public static bool IsTooOld(string? version) =>
        Version.TryParse(version?.Split('-', '+')[0], out Version? known) && known < s_oldest;
}
