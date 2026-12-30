using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>
/// TMDB in the metadata language with English as the fallback (D120): details through <c>translations</c>, episodes through
/// the English season, search and candidates merged with the English search, posters in the language.
/// </summary>
public sealed class TmdbLanguageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TmdbClient Client, StubHandler Handler) Create()
    {
        var tmdb = new TmdbFixture();
        return (tmdb.Client, tmdb.Handler);
    }

    private const string Translations = """
        "translations":{"translations":[
          {"iso_639_1":"en","iso_3166_1":"US","data":{"name":"Re:ZERO -Starting Life in Another World-","overview":"Subaru is summoned."}},
          {"iso_639_1":"de","iso_3166_1":"DE","data":{"name":"","overview":""}}]}
        """;

    [Fact]
    public async Task Details_without_a_translation_take_english_not_the_original()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/65942", $$$"""
            {"id":65942,"name":"Re\uff1a\u30bc\u30ed\u304b\u3089\u59cb\u3081\u308b\u7570\u4e16\u754c\u751f\u6d3b","original_name":"Re\uff1a\u30bc\u30ed\u304b\u3089\u59cb\u3081\u308b\u7570\u4e16\u754c\u751f\u6d3b","original_language":"ja","overview":"",
             "poster_path":"/ja.jpg",{{{Translations}}},
             "images":{"posters":[{"iso_639_1":"ja","file_path":"/ja.jpg"},{"iso_639_1":"en","file_path":"/en.jpg"},{"iso_639_1":null,"file_path":"/none.jpg"}]}}
            """);

        var record = await client.GetAsync(true, "65942", "de-DE", "DE", Ct);

        Assert.Equal(("Re:ZERO -Starting Life in Another World-", "Subaru is summoned.", "Re\uff1a\u30bc\u30ed\u304b\u3089\u59cb\u3081\u308b\u7570\u4e16\u754c\u751f\u6d3b"),
            (record!.Title, record.Summary, record.OriginalTitle));
        Assert.Equal(new Uri("https://image.tmdb.org/t/p/original/en.jpg"), Assert.Single(record.Images, i => i.Kind == MetadataImageKinds.Poster).Url);
        var query = Uri.UnescapeDataString(handler.Requests[0].RequestUri!.Query);
        Assert.Contains("append_to_response=credits,content_ratings,external_ids,keywords,translations,images", query, StringComparison.Ordinal);
        Assert.Contains("include_image_language=de,en,null", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Details_with_a_translation_and_a_poster_in_the_language_take_them()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/603", """
            {"id":603,"title":"Matrix","original_title":"The Matrix","original_language":"en","overview":"Neo, auf Deutsch.","poster_path":"/en.jpg",
             "translations":{"translations":[{"iso_639_1":"de","iso_3166_1":"DE","data":{"title":"Matrix","overview":"Neo, auf Deutsch."}},
                                             {"iso_639_1":"en","iso_3166_1":"US","data":{"title":"The Matrix","overview":"Neo."}}]},
             "images":{"posters":[{"iso_639_1":"en","file_path":"/en.jpg"},{"iso_639_1":"de","file_path":"/de.jpg"}]}}
            """);

        var record = await client.GetAsync(false, "603", "de-DE", "DE", Ct);

        Assert.Equal(("Matrix", "Neo, auf Deutsch."), (record!.Title, record.Summary));
        Assert.Equal(new Uri("https://image.tmdb.org/t/p/original/de.jpg"), Assert.Single(record.Images, i => i.Kind == MetadataImageKinds.Poster).Url);
    }

    [Fact]
    public async Task Details_in_the_original_language_keep_the_original_title()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1", """
            {"id":1,"name":"Dark","original_name":"Dark","original_language":"de","overview":"Winden.",
             "translations":{"translations":[{"iso_639_1":"en","iso_3166_1":"US","data":{"name":"Dark (EN)","overview":"Winden, in English."}}]}}
            """);

        var record = await client.GetAsync(true, "1", "de-DE", "DE", Ct);

        Assert.Equal(("Dark", "Winden."), (record!.Title, record.Summary));
    }

    [Fact]
    public async Task English_asks_once_without_translations()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/603", """{"id":603,"title":"The Matrix","poster_path":"/p.jpg"}""");

        var record = await client.GetAsync(false, "603", "en-US", "US", Ct);

        Assert.Equal("The Matrix", record!.Title);
        var query = Uri.UnescapeDataString(Assert.Single(handler.Requests).RequestUri!.Query);
        Assert.DoesNotContain("translations", query, StringComparison.Ordinal);
        Assert.DoesNotContain("include_image_language", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Season_fills_numbered_or_empty_episodes_from_english()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/65942/season/1", """
            {"name":"Staffel 1","overview":"","episodes":[
              {"id":11,"episode_number":1,"name":"Das Ende des Anfangs","overview":"\u00dcbersetzt."},
              {"id":12,"episode_number":2,"name":"Folge 2","overview":""}]}
            """).On("/3/tv/65942/season/1", """
            {"name":"Season 1","overview":"The first season.","episodes":[
              {"id":11,"episode_number":1,"name":"The End of the Beginning","overview":"Translated."},
              {"id":12,"episode_number":2,"name":"Reunion with the Witch","overview":"Subaru wakes up."}]}
            """);

        var (season, episodes) = (await client.GetSeasonAsync("65942", 1, "de-DE", Ct))!;

        Assert.Equal("The first season.", season.Summary);
        Assert.Equal([("Das Ende des Anfangs", "\u00dcbersetzt."), ("Reunion with the Witch", "Subaru wakes up.")],
            episodes.Select(e => (e.Data.Title!, e.Data.Summary!)));
        Assert.Contains("language=en-US", handler.Requests[1].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fully_translated_season_asks_only_once()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1/season/1", """
            {"name":"Staffel 1","overview":"Erste.","episodes":[{"id":11,"episode_number":1,"name":"Geheimnisse","overview":"Winden."}]}
            """);

        var (_, episodes) = (await client.GetSeasonAsync("1", 1, "de-DE", Ct))!;

        Assert.Equal("Geheimnisse", Assert.Single(episodes).Data.Title);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("Episode 3", true)]
    [InlineData("Folge 12", true)]
    [InlineData("Ep. 4", true)]
    [InlineData(null, true)]
    [InlineData("Chapter 1: The Mandalorian", false)]
    [InlineData("1x01", false)]
    [InlineData("Pilot", false)]
    public void Placeholder_titles_are_a_word_and_a_number(string? title, bool placeholder) =>
        Assert.Equal(placeholder, TmdbClient.IsPlaceholder(title));

    private const string GermanSearch = """
        {"results":[{"id":65942,"name":"Re\uff1a\u30bc\u30ed\u304b\u3089\u59cb\u3081\u308b\u7570\u4e16\u754c\u751f\u6d3b","original_name":"Re\uff1a\u30bc\u30ed\u304b\u3089\u59cb\u3081\u308b\u7570\u4e16\u754c\u751f\u6d3b","original_language":"ja","overview":"","poster_path":"/re.jpg"},
                    {"id":2,"name":"Matrix","original_name":"The Matrix","original_language":"en","overview":"Deutsch.","poster_path":"/../x.jpg"}]}
        """;

    private const string EnglishSearch = """
        {"results":[{"id":65942,"name":"Re:ZERO -Starting Life in Another World-","original_name":"Re\uff1a\u30bc\u30ed\u304b\u3089\u59cb\u3081\u308b\u7570\u4e16\u754c\u751f\u6d3b","original_language":"ja","overview":"Subaru."},
                    {"id":3,"name":"Re:Monster","original_name":"Re:Monster","original_language":"ja"}]}
        """;

    [Fact]
    public async Task Search_in_another_language_also_matches_the_english_title()
    {
        var (client, handler) = Create();
        handler.On("/3/search/tv", GermanSearch).On("/3/search/tv", EnglishSearch);

        Assert.Equal("65942", await client.SearchAsync(true, "Re ZERO Starting Life in Another World", null, "de-DE", Ct));
        Assert.Equal(["language=de-DE", "language=en-US"],
            handler.Requests.Select(r => r.RequestUri!.Query.Split('&').Single(p => p.StartsWith("language=", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task Candidates_show_the_language_else_english_and_only_safe_poster_paths()
    {
        var (client, handler) = Create();
        handler.On("/3/search/tv", GermanSearch).On("/3/search/tv", EnglishSearch);

        var candidates = await client.SearchCandidatesAsync(true, "Re", null, "de-DE", 20, Ct);

        Assert.Equal([
            new MetadataCandidate("65942", "Re:ZERO -Starting Life in Another World-", "Re\uff1a\u30bc\u30ed\u304b\u3089\u59cb\u3081\u308b\u7570\u4e16\u754c\u751f\u6d3b", null, "Subaru.", "re.jpg"),
            new MetadataCandidate("2", "Matrix", "The Matrix", null, "Deutsch.", null),
            new MetadataCandidate("3", "Re:Monster", "Re:Monster", null, null, null),
        ], candidates);
    }

    [Theory]
    [InlineData("/abc_DEF-1.jpg", true)]
    [InlineData("/abc.png", true)]
    [InlineData("/abc.gif", false)]
    [InlineData("/../abc.jpg", false)]
    [InlineData("/a/b.jpg", false)]
    [InlineData("abc.jpg", false)]
    [InlineData("//evil.example/a.jpg", false)]
    [InlineData("/abc.jpg\n", false)]
    [InlineData(null, false)]
    public void Only_plain_tmdb_file_names_pass_through(string? path, bool valid) =>
        Assert.Equal(valid, TmdbImages.IsImagePath(path));
}
