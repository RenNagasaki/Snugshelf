using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Items.Kinds;

/// <summary>
/// The catalogue side of item kinds (D165): a top-level kind with a content kind is a catalogue title, and its content kind
/// maps to <see cref="DiscoverKind"/> (movie = movie, series = show).
/// </summary>
public static class CatalogueKinds
{
    public static DiscoverKind ToDiscoverKind(this ContentKind content) => content == ContentKind.Series ? DiscoverKind.Show : DiscoverKind.Movie;

    public static ContentKind ToContentKind(this DiscoverKind kind) => kind == DiscoverKind.Show ? ContentKind.Series : ContentKind.Movie;

    /// <summary>The Discover kind of a top-level kind with a content kind, else <c>null</c> (season, episode, clip, unregistered).</summary>
    public static DiscoverKind? DiscoverKindOf(this IItemKinds kinds, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return kinds.Describe(kind) is { ContentKind: { } content } descriptor && descriptor.Role.IsTopLevel() ? content.ToDiscoverKind() : null;
    }

    /// <summary>Top-level kinds with a content kind (movie, show).</summary>
    public static ItemKind[] Titles(this IItemKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return [.. kinds.TopLevel.Where(k => kinds.Describe(k)?.ContentKind is not null)];
    }

    /// <summary>Top-level kinds whose content kind is that of <paramref name="kind"/>.</summary>
    public static ItemKind[] TitlesOf(this IItemKinds kinds, DiscoverKind kind)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        var content = kind.ToContentKind();
        return [.. kinds.TopLevel.Where(k => kinds.Describe(k)?.ContentKind == content)];
    }
}
