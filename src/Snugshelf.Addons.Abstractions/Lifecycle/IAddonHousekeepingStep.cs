using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Abstractions.Lifecycle;

/// <summary>What a housekeeping step sees: the run's time and the store bound to the call's transaction.</summary>
public sealed record AddonHousekeepingContext(DateTimeOffset Now, IAddonStore Store)
{
    /// <summary>The feed entry states bound to the call's transaction (contract 1.8.0); a host since 1.8.0 always sets them.</summary>
    public IAddonFeedStates? FeedStates { get; init; }

    /// <summary>The own notifications bound to the call's transaction (contract 1.8.0); a host since 1.8.0 always sets them.</summary>
    public IAddonNotifications? Notifications { get; init; }
}

/// <summary><see cref="More"/>: work remains, the host calls the step again in a new transaction; <see cref="Deleted"/> is logged.</summary>
public sealed record AddonHousekeepingResult(bool More, int Deleted = 0);

/// <summary>
/// A retention step in the nightly job <c>housekeeping</c> (D57, D63), registered with <c>AddHousekeepingStep</c>. Works
/// in batches: one transaction per call.
/// </summary>
public interface IAddonHousekeepingStep
{
    /// <summary>Local name (rule of <see cref="AddonNames"/>), the counter name in the log.</summary>
    string Name { get; }

    Task<AddonHousekeepingResult> RunAsync(AddonHousekeepingContext context, CancellationToken cancellationToken);
}
