using System.Text.Json;

namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>
/// What happens to an item or user-item key present at both items when the core merges a source item into a target
/// (ADDONS.md 6.2). A key only at the source moves to the target in every policy.
/// </summary>
public enum AddonMergePolicy
{
    /// <summary>The target's value stays (default).</summary>
    KeepTarget,

    /// <summary>The value with the later <c>UpdatedAt</c> stays.</summary>
    KeepNewer,

    /// <summary>The addon's callback decides.</summary>
    Custom,
}

/// <summary>A key present at both items of a merge, handed to a <see cref="AddonMergePolicy.Custom"/> callback.</summary>
/// <param name="Source">The entry at the source item, which goes away with it.</param>
/// <param name="Target">The entry at the target item, which keeps the returned value.</param>
/// <param name="Store">The store bound to the merge transaction.</param>
/// <param name="Services">The addon's services in the scope of the merge.</param>
public sealed record AddonMergeConflict(AddonStoreEntry Source, AddonStoreEntry Target, IAddonStore Store, IServiceProvider Services);

/// <summary>The custom merge callback: returns the value the target keeps.</summary>
public delegate Task<JsonElement> AddonMergeCallback(AddonMergeConflict conflict, CancellationToken cancellationToken);
