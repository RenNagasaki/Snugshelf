using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Abstractions;

/// <summary>
/// Entry point of an addon (ADDONS.md 2.1): the manifest's <c>entry.type</c> implements it with a public parameterless
/// constructor. The host calls <see cref="Configure"/> once per start, after the load checks of the manifest.
/// </summary>
public interface IAddon
{
    /// <summary>Registers every contribution and the addon's services. An exception refuses exactly this addon.</summary>
    void Configure(IAddonBuilder builder);
}
