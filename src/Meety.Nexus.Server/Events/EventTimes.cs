namespace Meety.Nexus.Server.Events;

/// <summary>Part of the protocol, not a setting: clients give up a stream that is silent for 12
/// seconds. Tests shorten the times.</summary>
public sealed record EventTimes
{
    /// <summary>The longest silence on a working stream.</summary>
    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>A client that takes nothing for so long is gone or too slow.</summary>
    public TimeSpan Write { get; init; } = TimeSpan.FromSeconds(10);
}
