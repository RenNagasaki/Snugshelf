using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Tests.Items.Kinds;

/// <summary>The video kind names as plain values; this project does not reference the video module.</summary>
internal static class TestKinds
{
    public static readonly ItemKind Movie = ItemKind.Parse("movie");

    public static readonly ItemKind Show = ItemKind.Parse("show");

    public static readonly ItemKind Season = ItemKind.Parse("season");

    public static readonly ItemKind Episode = ItemKind.Parse("episode");

    public static readonly ItemKind Clip = ItemKind.Parse("clip");
}
