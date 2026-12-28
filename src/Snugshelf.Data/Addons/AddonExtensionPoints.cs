using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Addons;

// Host-side lookups the loader fills from the loaded addons; the defaults below apply when no addon is loaded.

public enum AddonMergePolicy
{
    /// <summary>The target item's row stays, the source row goes (default).</summary>
    KeepTarget,

    /// <summary>The row with the later <c>UpdatedAt</c> stays; on a tie the target's.</summary>
    KeepNewer,

    /// <summary>The addon's callback returns the value the target row keeps.</summary>
    Custom,
}

/// <summary>Both rows of one key that meet at the target of a merge.</summary>
public sealed record AddonMergeConflict(
    string AddonId,
    AddonDataScope Scope,
    string Key,
    Guid? UserId,
    Guid FromItemId,
    Guid IntoItemId,
    AddonStoreEntry Source,
    AddonStoreEntry Target);

/// <summary>Returns the JSON value the target row keeps; runs inside the merge transaction on its context.</summary>
public delegate Task<string> AddonCustomMerge(SnugshelfDbContext db, AddonMergeConflict conflict, CancellationToken cancellationToken);

public sealed record AddonMergeRule
{
    public AddonMergeRule(AddonMergePolicy policy, AddonCustomMerge? custom = null)
    {
        if ((policy == AddonMergePolicy.Custom) != (custom is not null))
            throw new ArgumentException("A callback belongs to the custom policy and only to it.", nameof(custom));
        Policy = policy;
        Custom = custom;
    }

    public static AddonMergeRule KeepTarget { get; } = new(AddonMergePolicy.KeepTarget);

    public AddonMergePolicy Policy { get; }

    public AddonCustomMerge? Custom { get; }
}

/// <summary>The merge rule an addon declared for a key (by key prefix); <see cref="AddonMergeRule.KeepTarget"/> otherwise.</summary>
public interface IAddonMergePolicies
{
    AddonMergeRule Resolve(string addonId, string key);
}

public sealed class NoAddonMergePolicies : IAddonMergePolicies
{
    public AddonMergeRule Resolve(string addonId, string key) => AddonMergeRule.KeepTarget;
}

/// <summary>
/// One addon's reactions inside core operations, called after the core deleted or moved the addon's scoped rows, on the
/// operation's context and in its transaction. An exception rolls the operation back as <see cref="AddonFailureException"/>.
/// <see cref="OnUserDeletingAsync"/> alone runs before the core and contains the addon's failures.
/// </summary>
public interface IAddonLifecycleCallback
{
    string AddonId { get; }

    /// <summary>Every batch of an item purge or library deletion (<see cref="PurgeBatch.Reason"/>), before its commit.</summary>
    Task OnItemsPurgedAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken);

    Task OnItemsMergedAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken);

    /// <summary>
    /// Before any row of the user goes. A failure of the addon is undone to a savepoint and reported by the implementation, so
    /// an exception means the transaction itself is unusable. Work after the commit goes to <see cref="UserDeletionContext.AfterCommit"/>.
    /// </summary>
    Task OnUserDeletingAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken);

    Task OnUserDeletedAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken);
}

public interface IAddonLifecycleCallbacks
{
    /// <summary>In load order.</summary>
    IReadOnlyList<IAddonLifecycleCallback> Callbacks { get; }
}

public sealed class NoAddonLifecycleCallbacks : IAddonLifecycleCallbacks
{
    public IReadOnlyList<IAddonLifecycleCallback> Callbacks { get; } = [];
}

/// <summary>An addon's own part of the data export, placed under <c>addons.&lt;addonId&gt;.&lt;Name&gt;</c>.</summary>
public interface IAddonExportPart
{
    string AddonId { get; }

    /// <summary>Unique per addon; <c>user</c> and <c>userItem</c> are taken by the store rows.</summary>
    string Name { get; }

    /// <summary>Only data of this user; its own context, read only.</summary>
    Task<JsonNode?> ExportAsync(Guid userId, CancellationToken cancellationToken);
}

public interface IAddonExportParts
{
    IReadOnlyList<IAddonExportPart> Parts { get; }
}

public sealed class NoAddonExportParts : IAddonExportParts
{
    public IReadOnlyList<IAddonExportPart> Parts { get; } = [];
}
