using Snugshelf.Core.Entities;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>The item kinds the video library types register (D165); only video code names them.</summary>
public static class VideoKinds
{
    public static readonly ItemKind Movie = ItemKind.Parse("movie");

    public static readonly ItemKind Show = ItemKind.Parse("show");

    public static readonly ItemKind Season = ItemKind.Parse("season");

    public static readonly ItemKind Episode = ItemKind.Parse("episode");

    public static readonly ItemKind Clip = ItemKind.Parse("clip");

    /// <summary>Every video kind, in the registry's <c>All</c> order (listed first, then by role).</summary>
    public static readonly IReadOnlyList<ItemKind> All = [Movie, Show, Season, Episode, Clip];
}
