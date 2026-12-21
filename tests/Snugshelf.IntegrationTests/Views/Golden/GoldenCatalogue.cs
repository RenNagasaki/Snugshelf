using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.Metadata.Anime;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.IntegrationTests.Views.Golden;

/// <summary>
/// The catalogue side of the golden scene: fixed TMDB answers (<see cref="FakeWeb"/>) for the Discover lists of movies,
/// shows and anime, the title pages of Arrival (329865), Dark (70523) and Severance (95396), Amy Adams (9273) with her
/// titles, and a recorded AniList season mapped through a Fribb file. <c>tv/top_rated</c> stays unanswered (a list TMDB
/// cannot answer). Lists are told apart by path, the shared <c>discover/*</c> paths by their query.
/// </summary>
internal static class GoldenCatalogue
{
    public const string ArrivalTmdb = "329865";
    public const string HiddenMovieTmdb = "335984";
    public const string DarkTmdb = "70523";
    public const string SeveranceTmdb = "95396";
    public const string FrierenTmdb = "209867";
    public const string AmyAdamsTmdb = "9273";

    public const string Mapping = """
        [{"anilist_id": 154587, "themoviedb_id": {"tv": 209867}}, {"anilist_id": 171018, "themoviedb_id": {"tv": 240411}}]
        """;

    private const string Season = """
        {"data": {"Page": {"pageInfo": {"hasNextPage": false}, "media": [
          {"id": 171018, "format": "TV", "title": {"english": "Dan Da Dan", "romaji": "Dandadan"}, "startDate": {"year": 2026}, "seasonYear": 2026},
          {"id": 154587, "format": "TV", "title": {"english": "Frieren", "romaji": "Sousou no Frieren"}, "startDate": {"year": 2026}, "seasonYear": 2026},
          {"id": 999001, "format": "MUSIC", "title": {"english": "Opening", "romaji": null}, "startDate": {"year": 2026}}
        ]}}}
        """;

    public static FakeWeb Tmdb() => new FakeWeb()
        .Json("/3/trending/movie/week", Page(2, Movie(ArrivalTmdb, "Arrival", "2016-11-10", "/arrival.jpg", 7.6, 18000), Movie(HiddenMovieTmdb, "Verborgen", "2020-02-01", "/hidden.jpg", 6.1, 300)))
        .Json("/3/movie/popular", Page(1, Movie("27205", "Inception", "2010-07-15", "/inception.jpg", 8.4, 36000), Movie("77", "Adult film", "2001-01-01", null, 5, 10, adult: true)))
        .Json("/3/movie/top_rated", Page(1, Movie("238", "The Godfather", "1972-03-14", "/godfather.jpg", 8.7, 20000)))
        .JsonFor("/3/discover/movie", "release_date.lte", Page(1, Movie("1184918", "Kinostart", "2026-11-20", "/kino.jpg", 7.0, 120)))
        .Json("/3/discover/movie", Page(1, Movie("1300001", "Demnächst", "2027-01-15", null, 0, 0)))
        .Json("/3/trending/tv/week", Page(1, Show(DarkTmdb, "Dark", "2017-12-01", "/dark.jpg", 8.4, 7000), Show(SeveranceTmdb, "Severance", "2022-02-17", "/severance.jpg", 8.4, 3000)))
        .Json("/3/tv/popular", Page(3, Show("1396", "Breaking Bad", "2008-01-20", "/bb.jpg", 8.9, 15000)))
        .Json("/3/tv/on_the_air", Page(1, Show(SeveranceTmdb, "Severance", "2022-02-17", "/severance.jpg", 8.4, 3000)))
        .Json("/3/tv/airing_today", Page(1, Show("4614", "NCIS", "2003-09-23", null, 7.6, 2000)))
        .JsonFor("/3/discover/tv", "with_original_language=ja&sort_by=popularity.desc&language=", Page(2, Show(FrierenTmdb, "Frieren", "2023-09-29", "/frieren.jpg", 8.8, 900)))
        .JsonFor("/3/discover/tv", "with_original_language=ja&sort_by=vote_average.desc", Page(1, Show("31910", "Naruto Shippuden", "2007-02-15", "/naruto.jpg", 8.5, 7000)))
        .JsonFor("/3/discover/tv", "with_original_language=ja&sort_by=popularity.desc&first_air_date.gte", Page(1, Show("300001", "Neuer Anime", "2027-01-08", null, 0, 0)))
        .JsonFor("/3/discover/tv", "with_original_language=ja&sort_by=popularity.desc&air_date.gte=2026-12-13&air_date.lte=2026-12-13", Page(1, Show("240411", "Dan Da Dan", "2024-10-04", "/dandadan.jpg", 8.6, 800)))
        .JsonFor("/3/discover/tv", "with_original_language=ja&sort_by=popularity.desc&air_date.gte", Page(1, Show(FrierenTmdb, "Frieren", "2023-09-29", "/frieren.jpg", 8.8, 900)))
        .Json("/3/discover/tv", Page(1, Show("300002", "Neue Serie", "2027-02-01", "/neu.jpg", 0, 0)))
        .Json("/3/movie/" + ArrivalTmdb, ArrivalTitle)
        .Json("/3/tv/" + DarkTmdb, DarkTitle)
        .Json("/3/tv/" + DarkTmdb + "/season/0", Episodes("2017-11-20"))
        .Json("/3/tv/" + DarkTmdb + "/season/1", Episodes("2017-12-01", "2017-12-01"))
        .Json("/3/tv/" + DarkTmdb + "/season/2", Episodes("2019-06-21", "2019-06-21"))
        .Json("/3/tv/" + DarkTmdb + "/season/3", Episodes("2020-06-27", "2020-06-27"))
        .Json("/3/tv/" + SeveranceTmdb, SeveranceTitle)
        .Json("/3/tv/" + SeveranceTmdb + "/season/1", Episodes("2022-02-17", "2022-02-17"))
        .Json("/3/tv/" + SeveranceTmdb + "/season/2", Episodes("2025-01-16", "2027-03-20"))
        .Json("/3/tv/" + FrierenTmdb, Show(FrierenTmdb, "Frieren", "2023-09-29", "/frieren.jpg", 8.8, 900))
        .Json("/3/tv/240411", Show("240411", "Dan Da Dan", "2024-10-04", "/dandadan.jpg", 8.6, 800))
        .Json("/3/person/" + AmyAdamsTmdb, """
            {"id": 9273, "name": "Amy Adams", "biography": "Amy Lou Adams is an American actress.", "birthday": "1974-08-20",
             "deathday": null, "place_of_birth": "Vicenza, Italy", "known_for_department": "Acting"}
            """)
        .Json("/3/person/" + AmyAdamsTmdb + "/combined_credits", """
            {"cast": [
              {"id": 329865, "media_type": "movie", "title": "Arrival", "release_date": "2016-11-10", "poster_path": "/arrival.jpg", "vote_average": 7.6, "vote_count": 18000},
              {"id": 4523, "media_type": "movie", "title": "Enchanted", "release_date": "2007-11-20", "poster_path": "/enchanted.jpg", "vote_average": 6.8, "vote_count": 6000},
              {"id": 72413, "media_type": "tv", "name": "Sharp Objects", "first_air_date": "2018-07-08", "poster_path": "/sharp.jpg", "vote_average": 7.9, "vote_count": 1500},
              {"id": 2224, "media_type": "tv", "name": "Late Show", "first_air_date": "2015-09-08", "genre_ids": [10767]},
              {"id": 9999, "media_type": "movie", "title": "Untitled Project"}
            ],
             "crew": [
              {"id": 4523, "media_type": "movie", "title": "Enchanted", "release_date": "2007-11-20", "department": "Production", "job": "Producer"}
            ]}
            """);

    public static FakeWeb AniList() => new FakeWeb().Json("/", Season);

    /// <summary>TMDB and image downloads go to <paramref name="web"/> on the scene clock; AniList to <paramref name="anilist"/>.</summary>
    public static void Use(IServiceCollection services, FakeWeb web, FakeWeb anilist, FakeTimeProvider clock)
    {
        services.AddSingleton<ITmdbClientProvider>(new FakeTmdbProvider(new TmdbClient(new HttpClient(web), "test-key", new SceneClockNoDelay(clock))));
        services.AddSingleton(new SafeDownloader(web, DownloadLimits.Default));
        services.AddHttpClient(AniListClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => anilist);
    }

    private const string ArrivalTitle = """
        {"id": 329865, "title": "Arrival", "original_title": "Arrival", "original_language": "en", "release_date": "2016-11-10",
         "tagline": "Why are they here?", "overview": "Twelve ships land.", "runtime": 116, "vote_average": 7.6, "vote_count": 18000,
         "poster_path": "/arrival.jpg", "backdrop_path": "/arrival-back.jpg", "genres": [{"id": 878, "name": "Science Fiction"}, {"id": 18, "name": "Drama"}],
         "images": {"backdrops": [{"file_path": "/arrival-back.jpg", "width": 1920, "height": 1080, "iso_639_1": null}],
                    "posters": [{"file_path": "/arrival.jpg", "width": 500, "height": 750, "iso_639_1": "en"}, {"file_path": "/arrival-de.jpg", "width": 500, "height": 750, "iso_639_1": "de"}]},
         "videos": {"results": [{"key": "tFMo3UJ4B4g", "name": "Official Trailer", "type": "Trailer", "site": "YouTube", "iso_639_1": "en", "official": true, "published_at": "2016-08-15T00:00:00.000Z"}]},
         "credits": {"cast": [{"id": 9273, "name": "Amy Adams", "character": "Louise Banks", "order": 0},
                              {"id": 17604, "name": "Jeremy Renner", "character": "Ian Donnelly", "order": 1, "profile_path": "/renner.jpg"}],
                     "crew": [{"id": 137427, "name": "Denis Villeneuve", "job": "Director", "department": "Directing"},
                              {"id": 1033, "name": "Eric Heisserer", "job": "Screenplay", "department": "Writing"}]},
         "release_dates": {"results": [{"iso_3166_1": "DE", "release_dates": [{"certification": "12", "type": 3}]},
                                       {"iso_3166_1": "US", "release_dates": [{"certification": "PG-13", "type": 3}]}]},
         "translations": {"translations": [{"iso_639_1": "de", "iso_3166_1": "DE", "data": {"title": "Arrival", "overview": "Zwölf Raumschiffe landen.", "tagline": "Warum sind sie hier?"}}]}}
        """;

    private const string DarkTitle = """
        {"id": 70523, "name": "Dark", "original_name": "Dark", "original_language": "de", "first_air_date": "2017-12-01",
         "overview": "A missing child.", "episode_run_time": [60], "vote_average": 8.4, "vote_count": 7000,
         "poster_path": "/dark.jpg", "backdrop_path": "/dark-back.jpg", "genres": [{"id": 18, "name": "Drama"}, {"id": 9648, "name": "Mystery"}],
         "external_ids": {"tvdb_id": 334824},
         "seasons": [{"season_number": 0, "name": "Specials", "episode_count": 1, "air_date": "2017-11-20"},
                     {"season_number": 1, "name": "Staffel 1", "episode_count": 2, "air_date": "2017-12-01"},
                     {"season_number": 2, "name": "Staffel 2", "episode_count": 2, "air_date": "2019-06-21"},
                     {"season_number": 3, "name": "Staffel 3", "episode_count": 2, "air_date": "2020-06-27"}],
         "created_by": [{"id": 1220, "name": "Baran bo Odar"}],
         "aggregate_credits": {"cast": [{"id": 1192274, "name": "Louis Hofmann", "order": 0, "roles": [{"character": "Jonas Kahnwald", "episode_count": 26}]}],
                               "crew": []},
         "content_ratings": {"results": [{"iso_3166_1": "DE", "rating": "16"}]},
         "videos": {"results": []},
         "translations": {"translations": [{"iso_639_1": "de", "iso_3166_1": "DE", "data": {"name": "Dark", "overview": "Ein Kind verschwindet."}}]}}
        """;

    private const string SeveranceTitle = """
        {"id": 95396, "name": "Severance", "original_name": "Severance", "original_language": "en", "first_air_date": "2022-02-17",
         "overview": "Work and life, severed.", "episode_run_time": [50], "vote_average": 8.4, "vote_count": 3000,
         "poster_path": "/severance.jpg", "genres": [{"id": 18, "name": "Drama"}],
         "external_ids": {"tvdb_id": 371980},
         "seasons": [{"season_number": 1, "name": "Season 1", "episode_count": 2, "air_date": "2022-02-17"},
                     {"season_number": 2, "name": "Season 2", "episode_count": 2, "air_date": "2025-01-16"}],
         "aggregate_credits": {"cast": [{"id": 6384, "name": "Adam Scott", "order": 0, "roles": [{"character": "Mark Scout", "episode_count": 19}]}], "crew": []},
         "content_ratings": {"results": [{"iso_3166_1": "DE", "rating": "16"}]},
         "videos": {"results": [{"key": "xEQP4VVuyrY", "name": "Teaser", "type": "Teaser", "site": "YouTube", "iso_639_1": "en", "official": true}]}}
        """;

    private static string Page(int totalPages, params string[] results) =>
        $$"""{"page": 1, "total_pages": {{totalPages}}, "results": [{{string.Join(", ", results)}}]}""";

    private static string Movie(string id, string title, string releaseDate, string? poster, double rating, int votes, bool adult = false) =>
        $$"""{"id": {{id}}, "title": "{{title}}", "release_date": "{{releaseDate}}", "overview": "{{title}}.", "poster_path": {{Quoted(poster)}}, "vote_average": {{Number(rating)}}, "vote_count": {{votes}}, "adult": {{(adult ? "true" : "false")}}}""";

    private static string Show(string id, string name, string firstAirDate, string? poster, double rating, int votes) =>
        $$"""{"id": {{id}}, "name": "{{name}}", "first_air_date": "{{firstAirDate}}", "overview": "{{name}}.", "poster_path": {{Quoted(poster)}}, "vote_average": {{Number(rating)}}, "vote_count": {{votes}}}""";

    private static string Episodes(params string[] airDates) =>
        $$"""{"episodes": [{{string.Join(", ", airDates.Select((d, i) => $$"""{"episode_number": {{i + 1}}, "air_date": "{{d}}"}"""))}}]}""";

    private static string Quoted(string? value) => value is null ? "null" : "\"" + value + "\"";

    private static string Number(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The scene clock for "today" in list paths and aired checks, with retry backoff that does not wait.</summary>
    private sealed class SceneClockNoDelay(FakeTimeProvider clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
    }
}
