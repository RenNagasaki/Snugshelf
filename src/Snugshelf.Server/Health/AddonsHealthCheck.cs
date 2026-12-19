using Microsoft.Extensions.Diagnostics.HealthChecks;
using Snugshelf.Addons.Abstractions.Health;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Health;

/// <summary>
/// The ready check <c>addons</c> (work package scope item 4): runs every addon health check with a timeout of
/// <see cref="Timeout"/>; an error, a timeout or a degraded result reports <see cref="HealthStatus.Degraded"/> with the
/// failing checks as <c>&lt;addonId&gt;:&lt;name&gt;</c>, never unhealthy, so an addon never takes the server out of rotation.
/// </summary>
public sealed partial class AddonsHealthCheck(AddonRegistry registry, TimeProvider time, ILogger<AddonsHealthCheck> logger) : IHealthCheck
{
    public const string Name = "addons";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var checks = registry.Addons.SelectMany(a => a.Contributions.HealthChecks.Select(c => (Addon: a, Check: c))).ToList();
        var results = await Task.WhenAll(checks.Select(async c =>
        {
            var key = c.Addon.Prefixed(c.Check.Name);
            using var timeout = new CancellationTokenSource(Timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                await using var scope = c.Addon.Services.CreateAsyncScope();
                var check = (IAddonHealthCheck)scope.ServiceProvider.GetRequiredService(c.Check.CheckType);
                var result = await check.CheckAsync(linked.Token).WaitAsync(Timeout, time, cancellationToken).ConfigureAwait(false);
                return (Key: key, Problem: result.Status == AddonHealthStatus.Healthy ? null : result.Message ?? "degraded");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TimeoutException)
            {
                return (Key: key, Problem: $"no answer within {Timeout.TotalSeconds:0} s");
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return (Key: key, Problem: $"no answer within {Timeout.TotalSeconds:0} s");
            }
#pragma warning disable CA1031 // An addon check that throws degrades the server, it never makes it unhealthy.
            catch (Exception e)
#pragma warning restore CA1031
            {
                LogCheckFailed(logger, e, key);
                return (Key: key, Problem: $"{e.GetType().Name}: {e.Message}");
            }
        })).ConfigureAwait(false);

        var problems = results.Where(r => r.Problem is not null).ToDictionary(r => r.Key, r => (object)r.Problem!, StringComparer.Ordinal);
        return problems.Count == 0
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Degraded($"Addon checks degraded: {string.Join(", ", problems.Keys)}.", data: problems);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Addon health check {Check} failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception, string check);
}
