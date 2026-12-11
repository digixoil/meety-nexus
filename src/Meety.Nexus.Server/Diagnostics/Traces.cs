using System.Diagnostics;

namespace Meety.Nexus.Server.Diagnostics;

/// <summary>Work of the server that does not begin with a request gets a trace from here. The
/// database calls belong to it.</summary>
public static class Traces
{
    public const string SourceName = "Meety.Nexus";

    /// <summary>On every trace that has changed a call, also on the one that gets its meeting. So all that
    /// belongs to one call is found by its ID, which gives no access to anything.</summary>
    public const string CallId = "nexus.call.id";

    public const string CallState = "nexus.call.state";

    public static ActivitySource Source { get; } = new(SourceName, ComponentIdentity.Current.Version);
}
