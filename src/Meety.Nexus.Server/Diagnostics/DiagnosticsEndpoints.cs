using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Meety.Nexus.Server.Diagnostics;

/// <summary>Health and version. Open to everyone; they say nothing about users or calls.</summary>
public static class DiagnosticsEndpoints
{
    public const string ReadyTag = "ready";

    private const Entrance Open = Entrance.Client | Entrance.Local;

    public static IEndpointRouteBuilder MapDiagnosticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Live: the process answers. It stays live without a database, so it is not restarted in vain.
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).At(Open).AllowAnonymous();
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadyTag) }).At(Open).AllowAnonymous();
        endpoints.MapGet("/version", () =>
        {
            ComponentIdentity identity = ComponentIdentity.Current;
            return TypedResults.Ok(new VersionAnswer(identity.Product, identity.Version, identity.Commit));
        }).At(Open).AllowAnonymous();
        return endpoints;
    }

    public sealed record VersionAnswer(string Product, string Version, string? Commit);
}
