using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// The video item kinds with their role, flags, content kind and engine (D165, contract 1.3.0); the clip values
/// reproduce the clip exclusions.
/// </summary>
public static class VideoKindDescriptors
{
    public static readonly KindDescriptor Movie =
        new(VideoKinds.Movie.Value, KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, KindContent.Movie, Engines.VideoPlayer);

    public static readonly KindDescriptor Show = new(VideoKinds.Show.Value, KindRole.Series, KindFlags.Listed, KindContent.Series);

    public static readonly KindDescriptor Season = new(VideoKinds.Season.Value, KindRole.SeriesGroup, KindFlags.Listed);

    public static readonly KindDescriptor Episode =
        new(VideoKinds.Episode.Value, KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.VideoPlayer);

    public static readonly KindDescriptor Clip = new(VideoKinds.Clip.Value, KindRole.Standalone, KindFlags.FillerCapable, engine: Engines.VideoPlayer);
}
