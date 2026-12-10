using System.ComponentModel.DataAnnotations;

namespace Meety.Nexus.Server.Calls;

/// <summary>Settings under <c>Nexus:Calls</c>: how long each state lasts at most.</summary>
public sealed class CallOptions
{
    public const string SectionName = "Nexus:Calls";

    /// <summary>For a device to report that it rings.</summary>
    [Range(5, 300)]
    public int ConnectingSeconds { get; set; } = 20;

    /// <summary>For the recipient to answer.</summary>
    [Range(5, 300)]
    public int RingingSeconds { get; set; } = 45;

    /// <summary>For the meeting to be created.</summary>
    [Range(5, 120)]
    public int ProvisioningSeconds { get; set; } = 30;

    /// <summary>For somebody to hang up. Only the call ends then, not the meeting.</summary>
    [Range(1, 1440)]
    public int ReadyMinutes { get; set; } = 120;

    /// <summary>How long calls stay in the history.</summary>
    [Range(1, 3650)]
    public int HistoryDays { get; set; } = 30;

    /// <summary>Calls that a user may start.</summary>
    [Range(1, 10_000)]
    public int StartsPerMinute { get; set; } = 10;
}
