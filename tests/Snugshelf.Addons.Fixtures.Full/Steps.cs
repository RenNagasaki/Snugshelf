using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>Housekeeping step <c>trim</c>: counts <c>count:housekeeping</c>, one call per run.</summary>
internal sealed class TrimStep : IAddonHousekeepingStep
{
    public string Name => "trim";

    public async Task<AddonHousekeepingResult> RunAsync(AddonHousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await FixtureState.IncrementAsync(context.Store, "housekeeping", cancellationToken);
        return new AddonHousekeepingResult(More: false);
    }
}

/// <summary>Restore follow-up step <c>after-restore</c>: counts <c>count:restore</c>, reports one affected row.</summary>
internal sealed class AfterRestoreStep : IAddonRestoreFollowUpStep
{
    public string Name => "after-restore";

    public async Task<int> RunAsync(AddonRestoreContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await FixtureState.IncrementAsync(context.Store, "restore", cancellationToken);
        return 1;
    }
}

/// <summary>Start-up step <c>warm-up</c> in the addon slot: counts <c>count:startup</c>.</summary>
internal sealed class WarmUpStep(IAddonStore store) : IAddonStartupStep
{
    public string Name => "warm-up";

    public Task RunAsync(CancellationToken cancellationToken) => FixtureState.IncrementAsync(store, "startup", cancellationToken);
}
