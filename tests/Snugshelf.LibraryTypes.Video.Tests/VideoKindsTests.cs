using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.LibraryTypes.Video.Tests;

/// <summary>The video handlers register the kinds of D165 (work package decision 2).</summary>
public sealed class VideoKindsTests
{
    private static readonly ILibraryTypeHandler[] Handlers = [new ClipsHandler(), new MoviesHandler(), new ShowsHandler(), new YouTubeHandler()];

    [Fact]
    public void Each_handler_registers_its_kinds()
    {
        Assert.Equal([new ItemKindDescriptor(VideoKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie)],
            new MoviesHandler().Kinds);
        Assert.Equal(
        [
            new ItemKindDescriptor(VideoKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series),
            new ItemKindDescriptor(VideoKinds.Season, ItemKindRole.SeriesGroup, ItemKindFlags.Listed, null),
            new ItemKindDescriptor(VideoKinds.Episode, ItemKindRole.SeriesEntry, ItemKindFlags.Progress | ItemKindFlags.Listed, null),
        ], new ShowsHandler().Kinds);
        Assert.Equal([new ItemKindDescriptor(VideoKinds.Clip, ItemKindRole.Standalone, ItemKindFlags.FillerCapable, null)], new ClipsHandler().Kinds);
        Assert.Empty(((ILibraryTypeHandler)new YouTubeHandler()).Kinds);
    }

    [Fact]
    public void The_registry_of_the_video_handlers_keeps_the_api_enum_order()
    {
        var registry = new ItemKindRegistry(Handlers);

        Assert.Equal([VideoKinds.Movie, VideoKinds.Show, VideoKinds.Season, VideoKinds.Episode, VideoKinds.Clip], registry.All);
        Assert.Equal([LibraryTypeNames.Shows], registry.LibraryTypesWith(ItemKindRole.Series));
        Assert.Equal([LibraryTypeNames.Clips], registry.LibraryTypesWith(ItemKindFlags.FillerCapable));
        Assert.Equal([LibraryTypeNames.Movies, LibraryTypeNames.Shows], registry.LibraryTypesWith(ItemKindFlags.Listed));
    }
}
