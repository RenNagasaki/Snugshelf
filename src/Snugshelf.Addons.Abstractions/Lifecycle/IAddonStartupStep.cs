namespace Snugshelf.Addons.Abstractions.Lifecycle;

/// <summary>
/// A start-up step in the slot of the addons (after the core module slots, before setup), registered with
/// <c>AddStartupStep</c>; run in load order (first-party addons first), then by name.
/// </summary>
public interface IAddonStartupStep
{
    /// <summary>Local name (rule of <see cref="AddonNames"/>) for the log and the order.</summary>
    string Name { get; }

    Task RunAsync(CancellationToken cancellationToken);
}
