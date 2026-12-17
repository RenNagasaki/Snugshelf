using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// The stored vocabulary <see cref="CleanupScope"/> mapped to roles (D165, work package Scope 6): Movie = <c>Standalone</c>
/// with <see cref="ItemKindFlags.Listed"/>, Show = <c>Series</c>, Season = <c>SeriesGroup</c>, Episode = <c>SeriesEntry</c>,
/// MediaVersion = playable with <see cref="ItemKindFlags.Progress"/>.
/// </summary>
public static class CleanupScopeKinds
{
    /// <summary>The registered kinds a rule of <paramref name="scope"/> chooses as units, in <see cref="IItemKinds.All"/> order.</summary>
    public static IReadOnlyList<ItemKind> KindsOf(this IItemKinds kinds, CleanupScope scope)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return scope switch
        {
            CleanupScope.Movie => [.. kinds.WithRole(ItemKindRole.Standalone).Where(k => kinds.Has(k, ItemKindFlags.Listed))],
            CleanupScope.Show => kinds.WithRole(ItemKindRole.Series),
            CleanupScope.Season => kinds.WithRole(ItemKindRole.SeriesGroup),
            CleanupScope.Episode => kinds.WithRole(ItemKindRole.SeriesEntry),
            CleanupScope.MediaVersion => [.. kinds.Playable.Where(k => kinds.Has(k, ItemKindFlags.Progress))],
            _ => [],
        };
    }

    /// <summary>The item-level scope of a kind, <c>null</c> for a kind no item-level scope chooses (unregistered, not listed).</summary>
    public static CleanupScope? ScopeOf(this IItemKinds kinds, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return kinds.Describe(kind) switch
        {
            { Role: ItemKindRole.Standalone } d when d.Flags.HasFlag(ItemKindFlags.Listed) => CleanupScope.Movie,
            { Role: ItemKindRole.Series } => CleanupScope.Show,
            { Role: ItemKindRole.SeriesGroup } => CleanupScope.Season,
            { Role: ItemKindRole.SeriesEntry } => CleanupScope.Episode,
            _ => null,
        };
    }
}
