using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>The video item kinds with their role, flags and content kind (D165); the clip values reproduce the clip exclusions.</summary>
public static class VideoKindDescriptors
{
    public static readonly ItemKindDescriptor Movie =
        new(VideoKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie);

    public static readonly ItemKindDescriptor Show = new(VideoKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series);

    public static readonly ItemKindDescriptor Season = new(VideoKinds.Season, ItemKindRole.SeriesGroup, ItemKindFlags.Listed, null);

    public static readonly ItemKindDescriptor Episode =
        new(VideoKinds.Episode, ItemKindRole.SeriesEntry, ItemKindFlags.Progress | ItemKindFlags.Listed, null);

    public static readonly ItemKindDescriptor Clip = new(VideoKinds.Clip, ItemKindRole.Standalone, ItemKindFlags.FillerCapable, null);
}
