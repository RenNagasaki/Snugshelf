using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrPathsTests
{
    private static readonly PathMapping[] Mappings =
    [
        new("/tv", "/media/disk1/tv"),
        new("/tv/4k", "/media/disk2/tv4k"),
        new(@"D:\Movies\", "/media/disk3/movies"),
    ];

    [Theory]
    [InlineData("/tv/Show (2019)/Season 01/Show - S01E01.mkv", "/media/disk1/tv/Show (2019)/Season 01/Show - S01E01.mkv")]
    [InlineData("/tv", "/media/disk1/tv")]
    [InlineData("/tv/", "/media/disk1/tv")]
    [InlineData("/tv/4k/Show/x.mkv", "/media/disk2/tv4k/Show/x.mkv")]
    [InlineData(@"D:\Movies\Film (2020)\Film.mkv", "/media/disk3/movies/Film (2020)/Film.mkv")]
    [InlineData(@"d:\movies\Film (2020)\Film.mkv", "/media/disk3/movies/Film (2020)/Film.mkv")]
    [InlineData("/tvshows/x.mkv", "/tvshows/x.mkv")]
    public void The_longest_prefix_that_ends_at_a_path_boundary_maps(string foreign, string local) =>
        Assert.Equal(local, ArrPathMapper.ToLocal(foreign, Mappings));

    [Fact]
    public void Without_a_fitting_mapping_an_absolute_path_stays_and_others_are_null()
    {
        Assert.Equal("/data/movies/A.mkv", ArrPathMapper.ToLocal("/data/movies/A.mkv", []));
        Assert.Null(ArrPathMapper.ToLocal(@"E:\Other\A.mkv", Mappings));
        Assert.Null(ArrPathMapper.ToLocal("relative/A.mkv", Mappings));
        Assert.Null(ArrPathMapper.ToLocal("", Mappings));
    }

    [Theory]
    [InlineData("/tv/../etc/passwd")]
    [InlineData("/tv/Show/./x.mkv")]
    [InlineData(@"D:\Movies\..\Windows\x")]
    public void Dot_segments_never_map(string foreign) => Assert.Null(ArrPathMapper.ToLocal(foreign, Mappings));

    [Theory]
    [InlineData("/media/tv/Show", "/media/tv", true)]
    [InlineData("/media/tv", "/media/tv", true)]
    [InlineData("/media/tv2/Show", "/media/tv", false)]
    [InlineData("/media", "/media/tv", false)]
    [InlineData("/anything", "/", true)]
    public void IsUnder_respects_boundaries(string path, string folder, bool expected) =>
        Assert.Equal(expected, LocalPaths.IsUnder(path, folder));

    [Theory]
    [InlineData("/a/b/c.mkv", "/a/b")]
    [InlineData("/a", "/")]
    [InlineData("/", null)]
    public void Parent_of_a_local_path(string path, string? parent) => Assert.Equal(parent, LocalPaths.Parent(path));

    [Fact]
    public void Folders_come_from_the_libraries_of_the_kind_in_id_order_and_in_ordinal_order_inside_one()
    {
        var (first, second) = (Guid.Parse("0193a000-0000-7000-8000-000000000001"), Guid.Parse("0193a000-0000-7000-8000-000000000002"));
        ArrKindLibrary[] libraries =
        [
            ArrKindLibrary.Of(second, ServiceRules.Series, ["/s/2"]),
            ArrKindLibrary.Of(first, ServiceRules.Series, ["/s/b", "/s/B", "/s/a"]),
            ArrKindLibrary.Of(Guid.NewGuid(), ServiceRules.Movie, ["/m"]),
            ArrKindLibrary.Of(Guid.NewGuid(), null, ["/clips"]),
        ];

        Assert.Equal(["/s/B", "/s/a", "/s/b", "/s/2"], ArrLibraryFolders.FoldersOf(libraries, ArrKind.Sonarr));
        Assert.Equal(["/m"], ArrLibraryFolders.FoldersOf(libraries, ArrKind.Radarr));
        Assert.Null(libraries[3].Kind);
        Assert.True(ArrLibraryFolders.IsUnderAny("/s/a/x.mkv", ["/m", "/s/a"]));
        Assert.False(ArrLibraryFolders.IsUnderAny("/s/ab/x.mkv", ["/m", "/s/a"]));
        Assert.False(ArrLibraryFolders.IsUnderAny("/s/a", []));
    }
}
