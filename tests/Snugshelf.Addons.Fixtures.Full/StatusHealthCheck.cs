using Snugshelf.Addons.Abstractions.Health;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>Health check <c>status</c>: healthy, degraded with switch <c>health-degraded</c>, throws with <c>health-throws</c>.</summary>
internal sealed class StatusHealthCheck(IAddonStore store) : IAddonHealthCheck
{
    public const string DegradedMessage = "degraded by request";

    public async Task<AddonHealthResult> CheckAsync(CancellationToken cancellationToken)
    {
        if (await FixtureState.IsOnAsync(store, FixtureState.HealthThrows, cancellationToken))
            throw new InvalidOperationException("The Full fixture's health check throws by request.");
        if (await FixtureState.IsOnAsync(store, FixtureState.HealthDegraded, cancellationToken))
            return AddonHealthResult.Degraded(DegradedMessage);
        return AddonHealthResult.Healthy();
    }
}
