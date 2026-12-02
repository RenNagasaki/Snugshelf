using System.Text.Json.Nodes;
using Snugshelf.Data.LiveTv;

namespace Snugshelf.Data.Tests.LiveTv;

public class ClipRulesTests
{
    private static readonly DateTimeOffset Missing = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Folder_tags_are_normalized_folder_segments_without_the_file_name()
    {
        Assert.Equal(["ads", "night owl"], ClipRules.FolderTags("Ads/ Night   Owl /spot.mkv"));
        Assert.Equal(["ads", "xmas"], ClipRules.FolderTags("Ads/XMas/ads/spot.mkv"));
        Assert.Equal(["ads", "xmas"], ClipRules.FolderTags("xmas\\ads\\spot.mkv"));
        Assert.Empty(ClipRules.FolderTags("spot.mkv"));
        Assert.Empty(ClipRules.FolderTags(""));
    }

    [Fact]
    public void A_segment_longer_than_the_tag_limit_gives_no_tag()
    {
        var longest = new string('a', 100);
        var tooLong = new string('b', 101);

        Assert.Equal([longest, "ads"], ClipRules.FolderTags($"ads/{tooLong}/{longest}/spot.mkv"));
    }

    [Theory]
    [InlineData("""{"DefaultAgeRating":16}""", 16)]
    [InlineData("""{"DefaultAgeRating":0}""", 0)]
    [InlineData("""{"DefaultAgeRating":7}""", null)]
    [InlineData("""{"DefaultAgeRating":16.5}""", null)]
    [InlineData("""{"DefaultAgeRating":"16"}""", null)]
    [InlineData("""{"DefaultAgeRating":null}""", null)]
    [InlineData("{}", null)]
    [InlineData("[16]", null)]
    [InlineData("{not json", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Default_age_rating_is_an_integer_stage_or_null(string? json, int? expected)
    {
        Assert.Equal(expected, ClipRules.DefaultAgeRating(json));
    }

    [Fact]
    public void Default_age_rating_reads_a_built_object()
    {
        Assert.Equal(12, ClipRules.DefaultAgeRating(new JsonObject { [ClipRules.DefaultAgeRatingKey] = 12 }));
        Assert.Null(ClipRules.DefaultAgeRating((JsonObject?)null));
    }

    [Fact]
    public void Effective_prefers_the_own_rating_over_the_library_default()
    {
        Assert.Equal(12, ClipRules.Effective(12, 16));
        Assert.Equal(16, ClipRules.Effective(null, 16));
        Assert.Null(ClipRules.Effective(null, null));
    }

    [Fact]
    public void Tag_source_is_the_smallest_present_file()
    {
        ClipFile[] files =
        [
            new("/media/clips/b/x.mkv", "/media/clips", null),
            new("/media/clips/a/y.mkv", "/media/clips", Missing),
            new("/media/clips/c/z.mkv", "/media/clips", null),
        ];

        Assert.Equal("b/x.mkv", ClipRules.TagSourcePath(files));
    }

    [Fact]
    public void Tag_source_falls_back_to_the_smallest_missing_file()
    {
        ClipFile[] files =
        [
            new("/media/clips/b/x.mkv", "/media/clips", Missing),
            new("/media/other/a/y.mkv", "/media/other", Missing),
        ];

        Assert.Equal("a/y.mkv", ClipRules.TagSourcePath(files));
    }

    [Fact]
    public void Tag_source_is_null_without_files()
    {
        Assert.Null(ClipRules.TagSourcePath([]));
    }

    [Fact]
    public void Tag_source_normalizes_windows_separators()
    {
        ClipFile[] files = [new(@"D:\media\clips\Ads\XMas\spot.mkv", @"D:\media\clips", null)];

        Assert.Equal("Ads/XMas/spot.mkv", ClipRules.TagSourcePath(files));
    }
}
