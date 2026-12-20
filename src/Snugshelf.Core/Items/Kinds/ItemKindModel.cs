using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Items.Kinds;

/// <summary>
/// The neutral role of an item kind (D165). Core features decide by role, never by kind name. Container =
/// <see cref="Series"/> and <see cref="SeriesGroup"/>; playable = <see cref="Standalone"/> and <see cref="SeriesEntry"/>;
/// top level = <see cref="Standalone"/> and <see cref="Series"/>.
/// </summary>
public enum ItemKindRole
{
    /// <summary>A playable top-level title (movie, clip).</summary>
    Standalone,

    /// <summary>A container top-level title (show).</summary>
    Series,

    /// <summary>A numbered container below a series (season; number 0 = specials).</summary>
    SeriesGroup,

    /// <summary>A numbered playable below a group (episode, optional end number for multi-part entries).</summary>
    SeriesEntry,
}

/// <summary>Role sets of D165.</summary>
public static class ItemKindRoles
{
    public static bool IsPlayable(this ItemKindRole role) => role is ItemKindRole.Standalone or ItemKindRole.SeriesEntry;

    public static bool IsContainer(this ItemKindRole role) => role is ItemKindRole.Series or ItemKindRole.SeriesGroup;

    public static bool IsTopLevel(this ItemKindRole role) => role is ItemKindRole.Standalone or ItemKindRole.Series;
}

/// <summary>Flags per item kind (D165).</summary>
[Flags]
public enum ItemKindFlags
{
    None = 0,

    /// <summary>Tracks position and watched state; trickplay and continue watching need it; item state writes need it or a container role.</summary>
    Progress = 1,

    /// <summary>
    /// Appears in item lists, delta sync, browse, search, home, recommendations, collections and playlists; libraries with
    /// such kinds have pages, deletion rules and import targets.
    /// </summary>
    Listed = 2,

    /// <summary>May serve as a Live TV filler; libraries with such kinds are filler libraries (clip tag pass of the scan).</summary>
    FillerCapable = 4,
}

/// <summary>
/// What a top-level kind is for catalogue providers and media managers (D165): drives the movie/tv dispatch, the metadata
/// match (a kind without content kind gets none) and the *arr kind.
/// </summary>
public enum ContentKind
{
    Movie,
    Series,
}

/// <summary>How a library type registers one item kind (D165, ADDONS.md 2.2).</summary>
/// <param name="Kind">The kind as stored in <c>Item.Kind</c> and answered by the API.</param>
/// <param name="Role">The neutral role core features decide by.</param>
/// <param name="Flags">Progress, listed, filler-capable.</param>
/// <param name="ContentKind">Only for top-level kinds that catalogue providers know, else <c>null</c>.</param>
/// <param name="Engine">The native engine a playable kind plays with (ADDONS.md 5.3), <c>null</c> for a container.</param>
public sealed record ItemKindDescriptor(ItemKind Kind, ItemKindRole Role, ItemKindFlags Flags, ContentKind? ContentKind, string? Engine = null);
