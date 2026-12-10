using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Meety.Nexus.Server.Diagnostics;

/// <summary>Health and version. Open to everyone; they say nothing about users or calls.</summary>
public static class DiagnosticsEndpoints
{
    public const string ReadyTag = "ready";

    public static IEndpointRouteBuilder MapDiagnosticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Live: the process answers. It stays live without a database, so it is not restarted in vain.
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadyTag) });
        endpoints.MapGet("/version", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            ComponentIdentity identity = ComponentIdentity.Current;
            return TypedResults.Ok(new VersionAnswer(identity.Product, identity.Version, identity.Commit));
        });
        return endpoints;
    }

    public sealed record VersionAnswer(string Product, string Version, string? Commit);
}
