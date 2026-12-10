using System.Diagnostics;

namespace Meety.Nexus.Server.Diagnostics;

/// <summary>Work of the server that does not begin with a request gets a trace from here. The
/// database calls belong to it.</summary>
public static class Traces
{
    public const string SourceName = "Meety.Nexus";

    public static ActivitySource Source { get; } = new(SourceName, ComponentIdentity.Current.Version);
}
