using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.LibraryTypes.Video.Tests;

/// <summary>The video library types register the kinds of D165 with their engines (D168 (2)) through the contract.</summary>
public sealed class VideoKindsTests
{
    [Fact]
    public void Each_type_registers_its_kinds()
    {
        Assert.Equal([new KindDescriptor("movie", KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, KindContent.Movie, Engines.VideoPlayer)],
            new MoviesType().Kinds);
        Assert.Equal(
        [
            new KindDescriptor("show", KindRole.Series, KindFlags.Listed, KindContent.Series),
            new KindDescriptor("season", KindRole.SeriesGroup, KindFlags.Listed),
            new KindDescriptor("episode", KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.VideoPlayer),
        ], new ShowsType().Kinds);
        Assert.Equal([new KindDescriptor("clip", KindRole.Standalone, KindFlags.FillerCapable, engine: Engines.VideoPlayer)], new ClipsType().Kinds);
        Assert.Empty(new YouTubeType().Kinds);
    }

    [Fact]
    public void Names_and_capabilities_stay_those_of_the_built_in_types()
    {
        ILibraryType[] types = [new ClipsType(), new MoviesType(), new ShowsType(), new YouTubeType()];

        Assert.Equal(
            [(LibraryTypeNames.Clips, true, true), (LibraryTypeNames.Movies, true, true), (LibraryTypeNames.Shows, true, true), (LibraryTypeNames.YouTube, false, false)],
            types.Select(t => (t.Name, t.HasFolders, t.HasItems)));
        Assert.Null(new YouTubeType().ParsePath("a.mkv"));
    }
}
