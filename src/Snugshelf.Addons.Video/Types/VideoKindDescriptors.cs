using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video;

internal static class VideoKindDescriptors
{
    public static readonly KindDescriptor Movie =
        new(VideoKinds.Movie, KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, KindContent.Movie, Engines.VideoPlayer);

    public static readonly KindDescriptor Show = new(VideoKinds.Show, KindRole.Series, KindFlags.Listed, KindContent.Series);

    public static readonly KindDescriptor Season = new(VideoKinds.Season, KindRole.SeriesGroup, KindFlags.Listed);

    public static readonly KindDescriptor Episode =
        new(VideoKinds.Episode, KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.VideoPlayer);

    public static readonly KindDescriptor Clip = new(VideoKinds.Clip, KindRole.Standalone, KindFlags.FillerCapable, engine: Engines.VideoPlayer);
}
