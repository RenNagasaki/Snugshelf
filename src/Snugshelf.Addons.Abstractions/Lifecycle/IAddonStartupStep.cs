namespace Snugshelf.Addons.Abstractions.Lifecycle;

/// <summary>
/// A start-up step in the slot of the addons (after the core module slots, before setup), registered with
/// <c>AddStartupStep</c>; ordered by addon id, then name.
/// </summary>
public interface IAddonStartupStep
{
    /// <summary>Local name (rule of <see cref="AddonNames"/>) for the log and the order.</summary>
    string Name { get; }

    Task RunAsync(CancellationToken cancellationToken);
}
