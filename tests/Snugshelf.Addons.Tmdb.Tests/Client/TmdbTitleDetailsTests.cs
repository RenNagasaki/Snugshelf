using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>The TMDB details call of the Discover detail page (D149) on canned responses in the shape TMDB delivers.</summary>
public sealed class TmdbTitleDetailsTests
{
    private static readonly string[] English = ["en"];

    private static readonly string[] German = ["de", "en"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TmdbClient Client, StubHandler Handler) Create()
    {
        var tmdb = new TmdbFixture();
        return (tmdb.Client, tmdb.Handler);
    }

    private const string MovieJson = """
        {"adult": false, "backdrop_path": "/backdrop.jpg", "genres": [{"id": 28, "name": "Action"}, {"id": 878, "name": "Science Fiction"}],
         "id": 603, "original_language": "en", "original_title": "The Matrix", "overview": "A hacker learns the truth.", "poster_path": "/poster.jpg",
         "release_date": "1999-03-31", "runtime": 136, "tagline": "Welcome to the Real World.", "title": "The Matrix",
         "vote_average": 8.217, "vote_count": 26412,
         "images": {"backdrops": [], "logos": [], "posters": []},
         "videos": {"results": []},
         "credits": {
           "cast": [
             {"adult": false, "gender": 2, "id": 2975, "known_for_department": "Acting", "name": "Laurence Fishburne", "profile_path": "/fish.jpg", "cast_id": 2, "character": "Morpheus", "credit_id": "52fe", "order": 1},
             {"adult": false, "gender": 2, "id": 6384, "known_for_department": "Acting", "name": "Keanu Reeves", "profile_path": "/keanu.jpg", "cast_id": 1, "character": "Neo", "credit_id": "52fd", "order": 0},
             {"adult": false, "gender": 1, "id": 530, "name": "Carrie-Anne Moss", "profile_path": "../evil.jpg", "character": "Trinity", "order": 2},
             {"name": "No id", "character": "Nobody", "order": 3}],
           "crew": [
             {"id": 9339, "name": "Lilly Wachowski", "profile_path": null, "department": "Writing", "job": "Writer", "credit_id": "a"},
             {"id": 9340, "name": "Lana Wachowski", "profile_path": "/lana.jpg", "department": "Writing", "job": "Writer", "credit_id": "b"},
             {"id": 1091, "name": "Joel Silver", "department": "Production", "job": "Producer", "credit_id": "c"},
             {"id": 9340, "name": "Lana Wachowski", "profile_path": "/lana.jpg", "department": "Directing", "job": "Director", "credit_id": "d"},
             {"id": 9339, "name": "Lilly Wachowski", "profile_path": null, "department": "Directing", "job": "Director", "credit_id": "e"}]},
         "release_dates": {"results": [
           {"iso_3166_1": "DE", "release_dates": [{"certification": "16", "iso_639_1": "", "note": "", "release_date": "1999-06-17T00:00:00.000Z", "type": 3}]},
           {"iso_3166_1": "US", "release_dates": [{"certification": "", "type": 1}, {"certification": "R", "type": 3}]}]}}
        """;

    [Fact]
    public async Task A_movie_has_its_texts_facts_certification_and_one_call_with_every_part()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/603", MovieJson);

        var details = await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "603", "en-US", "US", English, Ct);

        Assert.NotNull(details);
        Assert.Equal(
            ("The Matrix", "The Matrix", 1999, "Welcome to the Real World.", "A hacker learns the truth.", 136, "R", 82, 26412, false, "/poster.jpg", "/backdrop.jpg"),
            (details.Title, details.OriginalTitle, details.Year, details.Tagline, details.Overview, details.RuntimeMinutes, details.Certification,
                details.Rating, details.VoteCount, details.Adult, details.PosterPath, details.BackdropPath));
        Assert.Equal(["Action", "Science Fiction"], details.Genres);
        Assert.Single(handler.Requests);
        var query = Uri.UnescapeDataString(handler.Requests[0].RequestUri!.Query);
        Assert.Contains("language=en-US&append_to_response=images,videos,credits,release_dates&include_image_language=en,null&include_video_language=en,null", query, StringComparison.Ordinal);
        Assert.Equal("16", (await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "603", "en-US", "DE", English, Ct))!.Certification);
        Assert.Null((await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "603", "en-US", "FR", English, Ct))!.Certification);
    }

    [Fact]
    public async Task Movie_cast_follows_the_order_and_crew_lists_directors_before_writers_once_per_person()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/603", MovieJson);

        var details = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "603", "en-US", "US", English, Ct))!;

        Assert.Equal(
            [new TmdbCredit("6384", "Keanu Reeves", MetadataCreditKinds.Actor, "Neo", "/keanu.jpg"), new TmdbCredit("2975", "Laurence Fishburne", MetadataCreditKinds.Actor, "Morpheus", "/fish.jpg"),
                new TmdbCredit("530", "Carrie-Anne Moss", MetadataCreditKinds.Actor, "Trinity", null)],
            details.Cast);
        Assert.Equal(
            [new TmdbCredit("9340", "Lana Wachowski", MetadataCreditKinds.Director, "Director, Writer", "/lana.jpg"), new TmdbCredit("9339", "Lilly Wachowski", MetadataCreditKinds.Director, "Director, Writer", null)],
            details.Crew);
    }

    [Fact]
    public async Task Cast_and_crew_are_capped()
    {
        var (client, handler) = Create();
        var cast = string.Join(", ", Enumerable.Range(1, 30).Select(i => $$"""{"id": {{i}}, "name": "Actor {{i}}", "character": "R{{i}}", "order": {{30 - i}}}"""));
        var crew = string.Join(", ", Enumerable.Range(100, 15).Select(i => $$"""{"id": {{i}}, "name": "Writer {{i}}", "job": "Screenplay"}"""));
        handler.On("/3/movie/1", $$"""{"id": 1, "title": "Many", "credits": {"cast": [{{cast}}], "crew": [{{crew}}]} }""");

        var details = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "1", "en-US", "US", English, Ct))!;

        Assert.Equal(Enumerable.Range(11, 20).Reverse().Select(i => $"Actor {i}"), details.Cast.Select(c => c.Name));
        Assert.Equal(Enumerable.Range(100, 10).Select(i => $"Writer {i}"), details.Crew.Select(c => c.Name));
        Assert.All(details.Crew, c => Assert.Equal((MetadataCreditKinds.Writer, "Screenplay"), (c.Kind, c.Role)));
    }

    [Fact]
    public async Task Videos_are_youtube_trailers_and_teasers_with_a_valid_key_in_the_order_of_tmdb()
    {
        var (client, handler) = Create();
        static string Video(string key, string type = "Trailer", string site = "YouTube", bool official = false, string published = "2020-01-01T00:00:00.000Z") =>
            $$"""{"iso_639_1": "en", "iso_3166_1": "US", "name": "V {{key}}", "key": "{{key}}", "site": "{{site}}", "size": 1080, "type": "{{type}}", "official": {{(official ? "true" : "false")}}, "published_at": "{{published}}", "id": "x"}""";
        var videos = new[]
        {
            Video("vimeo00001", site: "Vimeo"), Video("featurette1", type: "Featurette"), Video("bad key!"), Video("short"),
            Video("old-official", official: true, published: "2019-01-01T00:00:00.000Z"),
            Video("new-official", type: "Teaser", official: true, published: "2021-06-23T16:00:13.000Z"),
        }.Concat(Enumerable.Range(10, 10).Select(i => Video($"fan_trailer{i}", published: $"2022-01-{i}T00:00:00.000Z")));
        handler.On("/3/movie/2", $$"""{"id": 2, "title": "Videos", "videos": {"results": [{{string.Join(", ", videos)}}]} }""");

        var details = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "2", "en-US", "US", English, Ct))!;

        Assert.Equal(["old-official", "new-official", .. Enumerable.Range(10, 10).Select(i => $"fan_trailer{i}")], details.Videos.Select(v => v.Key));
        Assert.Equal(
            new TmdbVideo("new-official", "V new-official", "Teaser", "en", true, new DateTimeOffset(2021, 6, 23, 16, 0, 13, TimeSpan.Zero)),
            details.Videos[1]);
    }

    private static string LanguageVideo(string key, string? language, bool official = false, string published = "2020-01-01T00:00:00.000Z") =>
        $$"""{"iso_639_1": {{(language is null ? "null" : $"\"{language}\"")}}, "name": "V {{key}}", "key": "{{key}}", "site": "YouTube", "type": "Trailer", "official": {{(official ? "true" : "false")}}, "published_at": "{{published}}"}""";

    [Fact]
    public async Task Videos_are_asked_in_the_sorted_valid_languages_and_come_with_their_language()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/8", $$"""
            {"id": 8, "title": "Languages", "original_language": "en",
             "videos": {"results": [{{LanguageVideo("none_video", null)}}, {{LanguageVideo("de_video", "de")}}]} }
            """);

        var details = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "8", "de-DE", "DE", ["en", "de", "en", "ger", "DE"], Ct))!;

        Assert.Equal([("none_video", null), ("de_video", "de")], details.Videos.Select(v => (v.Key, v.Language)));
        var query = Uri.UnescapeDataString(Assert.Single(handler.Requests).RequestUri!.Query);
        Assert.Contains("&include_video_language=de,en,null", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Videos_in_the_original_language_come_with_a_second_call()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/9", $$"""{"id": 9, "name": "Anime", "original_language": "ja", "videos": {"results": [{{LanguageVideo("en_trailer", "en")}}, {{LanguageVideo("none_video", null)}}]} }""");
        handler.On("/3/tv/9/videos", $$"""{"id": 9, "results": [{{LanguageVideo("ja_official", "ja", official: true)}}]}""");

        var details = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Series, "9", "de-DE", "DE", German, Ct))!;

        Assert.Equal("ja", details.OriginalLanguage);
        Assert.Equal(["en_trailer", "none_video", "ja_official"], details.Videos.Select(v => v.Key));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("?include_video_language=ja&api_key=v3key", Uri.UnescapeDataString(handler.Requests[1].RequestUri!.Query));
    }

    [Fact]
    public async Task Gallery_takes_twenty_backdrops_without_language_first_and_ten_posters_in_the_target_language_first()
    {
        var (client, handler) = Create();
        static string Image(string path, string? language) =>
            $$"""{"aspect_ratio": 1.778, "height": 1080, "iso_639_1": {{(language is null ? "null" : $"\"{language}\"")}}, "file_path": "{{path}}", "vote_average": 5.3, "vote_count": 3, "width": 1920}""";
        var backdrops = Enumerable.Range(1, 15).Select(i => Image($"/b-en{i}.jpg", "en"))
            .Concat(Enumerable.Range(1, 10).Select(i => Image($"/b-none{i}.jpg", null)))
            .Append(Image("/../b.jpg", null));
        var posters = Enumerable.Range(1, 6).Select(i => Image($"/p-en{i}.jpg", "en"))
            .Concat(Enumerable.Range(1, 3).Select(i => Image($"/p-none{i}.jpg", null)))
            .Concat(Enumerable.Range(1, 3).Select(i => Image($"/p-de{i}.jpg", "de")));
        handler.On("/3/movie/3", $$"""
            {"id": 3, "title": "Images", "original_language": "en",
             "images": {"backdrops": [{{string.Join(", ", backdrops)}}], "posters": [{{string.Join(", ", posters)}}]} }
            """);

        var details = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "3", "de-DE", "DE", German, Ct))!;

        Assert.Equal(
            [.. Enumerable.Range(1, 10).Select(i => $"/b-none{i}.jpg"), .. Enumerable.Range(1, 10).Select(i => $"/b-en{i}.jpg")],
            details.Backdrops.Select(b => b.Path));
        Assert.Equal(
            [.. Enumerable.Range(1, 3).Select(i => $"/p-de{i}.jpg"), .. Enumerable.Range(1, 6).Select(i => $"/p-en{i}.jpg"), "/p-none1.jpg"],
            details.Posters.Select(p => p.Path));
        Assert.Equal(new TmdbImage("/b-none1.jpg", 1920, 1080), details.Backdrops[0]);
        Assert.Equal("/p-de1.jpg", details.PosterPath);
        var query = Uri.UnescapeDataString(handler.Requests[0].RequestUri!.Query);
        Assert.Contains("append_to_response=images,videos,credits,release_dates,translations&include_image_language=de,null,en&include_video_language=de,en,null", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Texts_come_from_the_target_language_and_fall_back_to_english_not_the_original()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/4", """
            {"id": 4, "title": "Le Fabuleux Destin", "original_title": "Le Fabuleux Destin d'Am\u00e9lie Poulain", "original_language": "fr",
             "overview": "Original overview.", "tagline": "Original tagline.",
             "translations": {"translations": [
               {"iso_3166_1": "DE", "iso_639_1": "de", "name": "Deutsch", "english_name": "German", "data": {"title": "Die fabelhafte Welt der Am\u00e9lie", "overview": "", "tagline": ""}},
               {"iso_3166_1": "US", "iso_639_1": "en", "name": "English", "english_name": "English", "data": {"title": "Am\u00e9lie", "overview": "English overview.", "tagline": "English tagline."}}]}}
            """);

        var details = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "4", "de-DE", "DE", German, Ct))!;

        Assert.Equal(("Die fabelhafte Welt der Am\u00e9lie", "English overview.", "English tagline.", "Le Fabuleux Destin d'Am\u00e9lie Poulain"),
            (details.Title, details.Overview, details.Tagline, details.OriginalTitle));
    }

    private const string ShowJson = """
        {"adult": false, "id": 1399, "name": "Game of Thrones", "original_name": "Game of Thrones", "original_language": "en",
         "first_air_date": "2011-04-17", "tagline": "Winter is coming.", "overview": "Seven noble families.", "episode_run_time": [],
         "vote_average": 8.456, "vote_count": 24000, "poster_path": "/got.jpg", "backdrop_path": "/gotb.jpg",
         "created_by": [
           {"id": 9813, "credit_id": "5256", "name": "David Benioff", "original_name": "David Benioff", "gender": 2, "profile_path": "/benioff.jpg"},
           {"id": 228068, "credit_id": "552e", "name": "D. B. Weiss", "gender": 2, "profile_path": null}],
         "aggregate_credits": {
           "cast": [
             {"adult": false, "gender": 2, "id": 22970, "name": "Peter Dinklage", "profile_path": "/peter.jpg",
              "roles": [{"credit_id": "x1", "character": "Tyrion Lannister", "episode_count": 67}], "total_episode_count": 67, "order": 0},
             {"adult": false, "gender": 2, "id": 239019, "name": "Kit Harington", "profile_path": "/kit.jpg",
              "roles": [{"credit_id": "x2", "character": "Jon Snow", "episode_count": 62}, {"credit_id": "x3", "character": "Aegon Targaryen", "episode_count": 2}],
              "total_episode_count": 62, "order": 1}],
           "crew": [
             {"id": 47005, "name": "Alan Taylor", "profile_path": null, "jobs": [{"credit_id": "y1", "job": "Director", "episode_count": 7}, {"credit_id": "y2", "job": "Producer", "episode_count": 7}],
              "department": "Directing", "total_episode_count": 7},
             {"id": 9813, "name": "David Benioff", "profile_path": "/benioff.jpg", "jobs": [{"credit_id": "y3", "job": "Writer", "episode_count": 51}, {"credit_id": "y4", "job": "Director", "episode_count": 2}],
              "department": "Writing", "total_episode_count": 53},
             {"id": 1223784, "name": "Bryan Cogman", "jobs": [{"credit_id": "y5", "job": "Writer", "episode_count": 11}], "department": "Writing", "total_episode_count": 11},
             {"id": 5555, "name": "Ramin Djawadi", "jobs": [{"credit_id": "y6", "job": "Original Music Composer", "episode_count": 73}], "department": "Sound", "total_episode_count": 73}]},
         "content_ratings": {"results": [{"descriptors": [], "iso_3166_1": "US", "rating": "TV-MA"}, {"descriptors": [], "iso_3166_1": "DE", "rating": "16"}]}}
        """;

    [Fact]
    public async Task A_show_lists_creators_first_then_episode_directors_and_writers_by_episode_count()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1399", ShowJson);

        var details = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Series, "1399", "en-US", "US", English, Ct))!;

        Assert.Equal(
            [
                new TmdbCredit("9813", "David Benioff", MetadataCreditKinds.Writer, "Creator, Director, Writer", "/benioff.jpg"),
                new TmdbCredit("228068", "D. B. Weiss", MetadataCreditKinds.Writer, "Creator", null),
                new TmdbCredit("1223784", "Bryan Cogman", MetadataCreditKinds.Writer, "Writer", null),
                new TmdbCredit("47005", "Alan Taylor", MetadataCreditKinds.Director, "Director", null),
            ],
            details.Crew);
        Assert.Equal(
            [new TmdbCredit("22970", "Peter Dinklage", MetadataCreditKinds.Actor, "Tyrion Lannister", "/peter.jpg"), new TmdbCredit("239019", "Kit Harington", MetadataCreditKinds.Actor, "Jon Snow / Aegon Targaryen", "/kit.jpg")],
            details.Cast);
        Assert.Equal(("Game of Thrones", 2011, (int?)null, "TV-MA", 85, 24000), (details.Title, details.Year, details.RuntimeMinutes, details.Certification, details.Rating, details.VoteCount));
        var query = Uri.UnescapeDataString(handler.Requests[0].RequestUri!.Query);
        Assert.Contains("append_to_response=images,videos,aggregate_credits,content_ratings&", query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[]", null)]
    [InlineData("[0]", null)]
    [InlineData("[45, 60]", 45)]
    public async Task Show_runtime_is_the_first_episode_run_time(string runTimes, int? expected)
    {
        var (client, handler) = Create();
        handler.On("/3/tv/5", $$"""{"id": 5, "name": "Show", "episode_run_time": {{runTimes}}}""");

        Assert.Equal(expected, (await client.GetTitleDetailsAsync(CatalogueContentKinds.Series, "5", "en-US", "US", English, Ct))!.RuntimeMinutes);
    }

    [Fact]
    public async Task Adult_titles_are_flagged_and_an_unknown_title_is_null()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/6", """{"id": 6, "title": "Adult", "adult": true, "runtime": 0}""");

        var adult = (await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "6", "en-US", "US", English, Ct))!;

        Assert.Equal((true, (int?)null, (int?)null, 0), (adult.Adult, adult.RuntimeMinutes, adult.Rating, adult.VoteCount));
        Assert.Null(await client.GetTitleDetailsAsync(CatalogueContentKinds.Movie, "404", "en-US", "US", English, Ct));
        Assert.Equal(2, handler.Requests.Count);
    }
}
