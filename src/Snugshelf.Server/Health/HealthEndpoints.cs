using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Health;

/// <summary>
/// <c>/health/live</c> (Prozess lebt) und <c>/health/ready</c> (gestartet, nicht im Shutdown), immer ohne
/// <c>Http:BaseUrl</c> (ARCHITECTURE §9). Weitere Bereitschafts-Prüfungen (DB, T6) bekommen das Tag <see cref="ReadyTag"/>.
/// </summary>
public static class HealthEndpoints
{
    public const string ReadyTag = "ready";

    public static IServiceCollection AddSnugshelfHealth(this IServiceCollection services)
    {
        services.AddHealthChecks().AddCheck<ReadinessHealthCheck>("startup", tags: [ReadyTag]);
        return services;
    }

    public static IEndpointRouteBuilder MapSnugshelfHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains(ReadyTag) });
        return endpoints;
    }
}

public sealed class ReadinessHealthCheck(IReadiness readiness) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(readiness.IsReady ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("starting or stopping"));
}
