using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.LibraryTypes.Video.Tests;

public class ClipsHandlerTests
{
    private readonly ClipsHandler handler = new();

    [Fact]
    public void A_video_file_is_one_top_level_clip_anchored_by_its_whole_path()
    {
        var parsed = handler.ParsePath("ads/xmas/Spot_One.mkv");

        Assert.NotNull(parsed);
        var item = Assert.Single(parsed.Hierarchy);
        Assert.Equal(VideoKinds.Clip, item.Kind);
        Assert.Equal("Spot One", item.Title);
        Assert.Null(item.Year);
        Assert.Null(item.ExternalIds);
        Assert.Null(item.Extra);
        Assert.Equal("ads/xmas/Spot_One.mkv", parsed.AnchorKey);
        Assert.Null(parsed.VersionName);
        Assert.Null(parsed.PartNumber);
        Assert.Null(parsed.StackKey);
    }

    [Theory]
    [InlineData("Movie - cd1.mkv", "Movie - cd1")]
    [InlineData("sample.mkv", "sample")]
    [InlineData("extras/a.mp4", "a")]
    [InlineData("ads\\b.mkv", "b")]
    public void Part_suffixes_samples_and_extras_stay_clips(string path, string title)
    {
        var parsed = handler.ParsePath(path);

        Assert.NotNull(parsed);
        var item = Assert.Single(parsed.Hierarchy);
        Assert.Equal(VideoKinds.Clip, item.Kind);
        Assert.Equal(title, item.Title);
        Assert.Null(parsed.PartNumber);
        Assert.Null(parsed.StackKey);
        Assert.Equal(path.Replace('\\', '/'), parsed.AnchorKey);
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData("x.srt")]
    [InlineData("@eaDir/a.mkv")]
    [InlineData("ads/#recycle/a.mkv")]
    [InlineData(".hidden/a.mkv")]
    [InlineData("")]
    [InlineData("/")]
    public void Non_video_files_and_system_folders_do_not_parse(string path)
    {
        Assert.Null(handler.ParsePath(path));
    }

    [Fact]
    public void A_stem_without_title_characters_keeps_the_stem()
    {
        var parsed = handler.ParsePath("ads/--.mkv");

        Assert.Equal("--", Assert.Single(parsed!.Hierarchy).Title);
    }

    [Fact]
    public void Anchors_keep_the_case_of_the_path()
    {
        Assert.Equal("a.mkv", handler.ParsePath("a.mkv")!.AnchorKey);
        Assert.Equal("A.mkv", handler.ParsePath("A.mkv")!.AnchorKey);
    }

    [Fact]
    public void No_setting_affects_the_identity()
    {
        var before = JsonNode.Parse("""{"DefaultAgeRating":6}""")!.AsObject();
        var after = JsonNode.Parse("""{"DefaultAgeRating":16}""")!.AsObject();

        Assert.Equal(LibraryTypeNames.Clips, handler.LibraryType);
        Assert.Equal(IdentityImpact.None, handler.SettingsAffectIdentity(before, after));
        Assert.Equal(IdentityImpact.None, handler.SettingsAffectIdentity(null, after));
        Assert.Equal(IdentityImpact.None, handler.ItemSettingsAffectIdentity(before, after));
    }
}
