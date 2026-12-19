using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Metadata.Items;

/// <summary>Kind sets the metadata features ask for (D165), arrays so EF translates <c>Contains</c> over them on both providers.</summary>
public static class ItemKindSets
{
    /// <summary>Top-level kinds with <see cref="ItemKindFlags.Listed"/>: the titles of grids, collections, search and home (movie, show).</summary>
    public static ItemKind[] ListedTopLevel(this IItemKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return [.. kinds.TopLevel.Where(k => kinds.Has(k, ItemKindFlags.Listed))];
    }

    /// <summary>Kinds with <see cref="ItemKindFlags.Listed"/> and one of <paramref name="roles"/>.</summary>
    public static ItemKind[] ListedWithRole(this IItemKinds kinds, params ItemKindRole[] roles)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return [.. kinds.WithRole(roles).Where(k => kinds.Has(k, ItemKindFlags.Listed))];
    }

    /// <summary>The kind is registered with <paramref name="role"/>.</summary>
    public static bool Is(this IItemKinds kinds, ItemKind kind, ItemKindRole role)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return kinds.RoleOf(kind) == role;
    }

    /// <summary>
    /// A standalone kind without content kind (today: clip) has no catalogue identity: no metadata match, no refresh from a
    /// provider, no candidates.
    /// </summary>
    public static bool WithoutCatalogue(this IItemKinds kinds, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return kinds.Describe(kind) is { Role: ItemKindRole.Standalone, ContentKind: null };
    }
}
