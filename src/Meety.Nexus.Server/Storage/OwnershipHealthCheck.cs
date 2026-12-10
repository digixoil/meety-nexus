using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Meety.Nexus.Server.Storage;

/// <summary>Ready means: the database answers and this server may change it.</summary>
public sealed class OwnershipHealthCheck(DatabaseOwner owner) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(owner.Current is null ? HealthCheckResult.Unhealthy() : HealthCheckResult.Healthy());
}
