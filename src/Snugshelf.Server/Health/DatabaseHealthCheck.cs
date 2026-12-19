using Microsoft.Extensions.Diagnostics.HealthChecks;
using Snugshelf.Data;

namespace Snugshelf.Server.Health;

/// <summary>Bereitschaft: Die Datenbank antwortet (<see cref="IDatabaseProvider.CheckHealthAsync"/>).</summary>
public sealed class DatabaseHealthCheck(IDatabaseProvider provider) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var health = await provider.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
        return health.Healthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(health.Problem);
    }
}
