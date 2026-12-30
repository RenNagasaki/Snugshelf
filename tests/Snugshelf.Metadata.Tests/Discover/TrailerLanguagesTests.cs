using System.Globalization;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.Metadata.Tests.Discover;

/// <summary>The trailer languages of a viewer and the ranking of a title's trailers (D155 (3)).</summary>
public sealed class TrailerLanguagesTests
{
    private static CatalogueVideo Video(string key, string? language = "en", bool official = false, string published = "2020-01-01") =>
        new(key, "V " + key, "Trailer", language, official, DateTimeOffset.Parse(published + "T00:00:00Z", CultureInfo.InvariantCulture));

    private static CatalogueTitleDetails Details(string? originalLanguage, params CatalogueVideo[] trailers) => new()
    {
        Title = new CatalogueTitle("8", CatalogueContentKinds.Movie, "Ranked"),
        OriginalLanguage = originalLanguage,
        Trailers = trailers,
    };

    private static IEnumerable<string> Keys(IEnumerable<CatalogueVideo> videos) => videos.Select(v => v.Key);

    [Theory]
    [InlineData("ger", "de-DE", "de en")]
    [InlineData(null, "fr-FR", "fr en")]
    [InlineData("eng", "de-DE", "en de")]
    [InlineData("xyz", "de-DE", "de en")]
    public void The_audio_language_comes_first_then_the_server_language_then_english(string? audio, string server, string expected) =>
        Assert.Equal(expected.Split(' '), TrailerLanguages.Of(audio, server));

    [Fact]
    public void Official_ones_come_first_then_the_newest_and_at_most_ten()
    {
        var videos = new[] { Video("old-official", official: true, published: "2019-01-01"), Video("new-official", official: true, published: "2021-06-23") }
            .Concat(Enumerable.Range(10, 10).Select(i => Video($"fan{i}", published: $"2022-01-{i}")));

        var ranked = TrailerLanguages.Rank(Details(null, [.. videos]), ["en"]);

        Assert.Equal(["new-official", "old-official", .. Enumerable.Range(12, 8).Reverse().Select(i => $"fan{i}")], Keys(ranked));
    }

    [Theory]
    [InlineData("ger", "de_official de_old_fan en_official en_newer_fan fr_trailer none_newest")]
    [InlineData("eng", "en_official en_newer_fan de_official de_old_fan fr_trailer none_newest")]
    public void The_languages_of_the_viewer_come_before_foreign_ones_and_no_language_comes_last(string audio, string expected)
    {
        var details = Details("en",
            Video("none_newest", null, official: true, published: "2024-01-01"),
            Video("en_official", official: true),
            Video("en_newer_fan", published: "2023-01-01"),
            Video("de_old_fan", "de", published: "2010-01-01"),
            Video("de_official", "de", official: true, published: "2009-01-01"),
            Video("fr_trailer", "fr"));

        Assert.Equal(expected.Split(' '), Keys(TrailerLanguages.Rank(details, TrailerLanguages.Of(audio, "de-DE"))));
    }

    [Fact]
    public void The_original_language_ranks_after_english_and_before_foreign_ones()
    {
        var details = Details("ja",
            Video("none_video", null),
            Video("fr_newest", "fr", official: true, published: "2025-01-01"),
            Video("ja_fan", "ja"),
            Video("en_trailer"));

        Assert.Equal(["en_trailer", "ja_fan", "fr_newest", "none_video"], Keys(TrailerLanguages.Rank(details, TrailerLanguages.Of("ger", "de-DE"))));
    }
}
