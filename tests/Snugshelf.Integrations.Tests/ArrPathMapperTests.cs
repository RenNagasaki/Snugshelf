using Snugshelf.Core.Paths;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Tests;

/// <summary>Pfad-Mapping hin und zurück (D20, D40), Grenzen von Präfixen, Windows-Pfade der *arr-Seite.</summary>
public sealed class ArrPathMapperTests
{
    private static readonly ArrPathMapper Mapper = new();

    private static readonly PathMapping[] Mappings =
    [
        new("/tv", "/media/<redacted>/tv"),
        new("/tv/4k", "/media/<redacted>/tv4k"),
        new(@"D:\Movies\", "/media/<redacted>/movies"),
    ];

    [Theory]
    [InlineData("/tv/Show (2019)/Season 01/Show - S01E01.mkv", "/media/<redacted>/tv/Show (2019)/Season 01/Show - S01E01.mkv")]
    [InlineData("/tv", "/media/<redacted>/tv")]
    [InlineData("/tv/", "/media/<redacted>/tv")]
    [InlineData("/tv/4k/Show/x.mkv", "/media/<redacted>/tv4k/Show/x.mkv")]
    [InlineData(@"D:\Movies\Film (2020)\Film.mkv", "/media/<redacted>/movies/Film (2020)/Film.mkv")]
    [InlineData(@"d:\movies\Film (2020)\Film.mkv", "/media/<redacted>/movies/Film (2020)/Film.mkv")]
    public void ToLocal_maps_on_the_longest_matching_prefix(string foreign, string local) =>
        Assert.Equal(local, Mapper.ToLocal(foreign, Mappings));

    [Theory]
    [InlineData("/media/<redacted>/tv/Show (2019)/Season 01/Show - S01E01.mkv", "/tv/Show (2019)/Season 01/Show - S01E01.mkv")]
    [InlineData("/media/<redacted>/tv4k/Show/x.mkv", "/tv/4k/Show/x.mkv")]
    [InlineData("/media/<redacted>/movies/Film (2020)/Film.mkv", @"D:\Movies\Film (2020)\Film.mkv")]
    public void ToForeign_is_the_way_back(string local, string foreign)
    {
        Assert.Equal(foreign, Mapper.ToForeign(local, Mappings));
        Assert.Equal(local, Mapper.ToLocal(foreign, Mappings));
    }

    [Fact]
    public void A_prefix_matches_only_at_a_path_boundary()
    {
        Assert.Equal("/tvshows/x.mkv", Mapper.ToLocal("/tvshows/x.mkv", Mappings));
        Assert.Equal("/media/<redacted>/tvx/y.mkv", Mapper.ToForeign("/media/<redacted>/tvx/y.mkv", Mappings));
    }

    [Fact]
    public void Without_a_matching_mapping_an_absolute_path_stays_and_others_are_null()
    {
        Assert.Equal("/data/movies/A.mkv", Mapper.ToLocal("/data/movies/A.mkv", []));
        Assert.Equal("/data/movies/A.mkv", Mapper.ToForeign("/data/movies/A.mkv", []));
        Assert.Null(Mapper.ToLocal(@"E:\Other\A.mkv", Mappings));
        Assert.Null(Mapper.ToLocal("relative/A.mkv", Mappings));
        Assert.Null(Mapper.ToLocal("", Mappings));
    }

    [Theory]
    [InlineData("/tv/../etc/passwd")]
    [InlineData("/tv/Show/./x.mkv")]
    [InlineData(@"D:\Movies\..\Windows\x")]
    public void Dot_segments_never_map(string foreign) => Assert.Null(Mapper.ToLocal(foreign, Mappings));

    [Theory]
    [InlineData("/media/tv/Show", "/media/tv", true)]
    [InlineData("/media/tv", "/media/tv", true)]
    [InlineData("/media/tv2/Show", "/media/tv", false)]
    [InlineData("/media", "/media/tv", false)]
    [InlineData("/anything", "/", true)]
    public void IsUnder_respects_boundaries(string path, string folder, bool expected) =>
        Assert.Equal(expected, ArrPaths.IsUnder(path, folder));

    [Theory]
    [InlineData("/a/b/c.mkv", "/a/b")]
    [InlineData("/a", "/")]
    [InlineData("/", null)]
    public void Parent_of_a_local_path(string path, string? parent) => Assert.Equal(parent, ArrPaths.Parent(path));
}
