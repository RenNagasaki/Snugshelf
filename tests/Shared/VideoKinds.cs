using Snugshelf.Core.Entities;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>The item kinds of the first-party addon <c>snugshelf.video</c>, for tests that name them.</summary>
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

/// <summary>The library type names of <c>snugshelf.video</c>, as stored in <c>Library.Type</c>.</summary>
public static class VideoTypeNames
{
    public const string Movies = "movies";
    public const string Shows = "shows";
    public const string Clips = "clips";
}
