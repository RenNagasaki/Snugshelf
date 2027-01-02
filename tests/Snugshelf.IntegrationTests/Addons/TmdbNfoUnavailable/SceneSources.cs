using System.Net;
using System.Text.Json.Nodes;
using SkiaSharp;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>What the outside answers in <see cref="TmdbNfoScene"/>: TMDB with its images, the NFO texts and a Plex server.</summary>
internal static class SceneSources
{
    private static readonly string[] Images =
    [
        "matrix", "matrix-back", "dune", "dune-back", "heat", "heat-back", "harbor", "harbor-back", "harbor-s1", "harbor-e1", "harbor-e2",
        "lantern", "lantern-s1", "lantern-e1", "quarry", "ronin",
    ];

    public static FakeWeb Tmdb()
    {
        var web = new FakeWeb()
            .Json("/3/movie/603", """
                {"id": 603, "title": "The Matrix", "original_title": "The Matrix", "overview": "A hacker learns the truth.", "release_date": "1999-03-31",
                 "vote_average": 8.2, "runtime": 136, "original_language": "en", "genres": [{"id": 28, "name": "Action"}],
                 "keywords": {"keywords": [{"id": 1, "name": "simulation"}]}, "external_ids": {"imdb_id": "tt0133093"},
                 "belongs_to_collection": {"id": 2344, "name": "The Matrix Collection"},
                 "release_dates": {"results": [{"iso_3166_1": "US", "release_dates": [{"certification": "R"}]}, {"iso_3166_1": "DE", "release_dates": [{"certification": "16"}]}]},
                 "credits": {"cast": [{"id": 6384, "name": "Keanu Reeves", "character": "Neo", "order": 0, "profile_path": "/keanu.jpg"}],
                             "crew": [{"id": 9340, "name": "Lana Wachowski", "job": "Director"}]},
                 "poster_path": "/matrix.jpg", "backdrop_path": "/matrix-back.jpg"}
                """)
            .Json("/3/movie/438631", """
                {"id": 438631, "title": "Dune", "original_title": "Dune", "overview": "A desert planet.", "release_date": "2021-09-15",
                 "vote_average": 7.8, "runtime": 155, "original_language": "en", "genres": [{"id": 878, "name": "Science Fiction"}],
                 "keywords": {"keywords": [{"id": 2, "name": "desert"}]}, "external_ids": {"imdb_id": "tt1160419"},
                 "belongs_to_collection": {"id": 726871, "name": "Dune Collection"},
                 "release_dates": {"results": [{"iso_3166_1": "US", "release_dates": [{"certification": "PG-13"}]}, {"iso_3166_1": "DE", "release_dates": [{"certification": "12"}]}]},
                 "credits": {"cast": [{"id": 505710, "name": "Zendaya", "character": "Chani", "order": 0, "profile_path": "/zendaya.jpg"},
                                      {"id": 1158, "name": "Al Pacino", "character": "Guest", "order": 1, "profile_path": "/pacino.jpg"}], "crew": []},
                 "poster_path": "/dune.jpg", "backdrop_path": "/dune-back.jpg"}
                """)
            .Json("/3/movie/949", """
                {"id": 949, "title": "Heat", "original_title": "Heat", "overview": "A heist in Los Angeles.", "release_date": "1995-12-15",
                 "vote_average": 7.9, "runtime": 170, "original_language": "en", "genres": [{"id": 80, "name": "Crime"}],
                 "keywords": {"keywords": [{"id": 3, "name": "heist"}]}, "external_ids": {"imdb_id": "tt0113277"},
                 "credits": {"cast": [{"id": 1158, "name": "Al Pacino", "character": "Vincent Hanna", "order": 0, "profile_path": "/pacino.jpg"}],
                             "crew": [{"id": 638, "name": "Michael Mann", "job": "Director"}]},
                 "poster_path": "/heat.jpg", "backdrop_path": "/heat-back.jpg"}
                """)
            .JsonFor("/3/search/movie", "query=Ronin", """{"results": [{"id": 8195, "title": "Ronin", "original_title": "Ronin", "original_language": "en", "release_date": "1998-09-25"}]}""")
            .Json("/3/movie/8195", """{"id": 8195, "title": "Ronin", "overview": "A case.", "release_date": "1998-09-25", "vote_average": 7.0, "original_language": "en", "genres": [], "poster_path": "/ronin.jpg"}""")
            .Json("/3/movie/550", """{"id": 550, "title": "Fight Club", "release_date": "1999-10-15", "original_language": "en", "genres": [], "poster_path": "/fight.jpg"}""")
            .Json("/3/movie/551", """{"id": 551, "title": "The Poseidon Adventure", "release_date": "1972-12-01", "original_language": "en", "genres": []}""")
            .Json("/3/tv/1399", """
                {"id": 1399, "name": "Harbor", "original_name": "Harbor", "overview": "Ships come and go.", "first_air_date": "2010-04-17",
                 "vote_average": 8.4, "status": "Returning Series", "original_language": "en", "genres": [{"id": 18, "name": "Drama"}],
                 "keywords": {"results": [{"id": 4, "name": "sea"}]}, "external_ids": {"imdb_id": "tt0944947", "tvdb_id": 121361},
                 "content_ratings": {"results": [{"iso_3166_1": "US", "rating": "TV-MA"}, {"iso_3166_1": "DE", "rating": "16"}]},
                 "credits": {"cast": [{"id": 239019, "name": "Kit Harington", "character": "Jon", "order": 0, "profile_path": "/kit.jpg"}], "crew": []},
                 "poster_path": "/harbor.jpg", "backdrop_path": "/harbor-back.jpg",
                 "seasons": [{"season_number": 1, "name": "Season 1", "episode_count": 2, "air_date": "2010-04-17"}]}
                """)
            .Json("/3/tv/1399/season/1", """
                {"name": "Season 1", "overview": "The first year.", "air_date": "2010-04-17", "poster_path": "/harbor-s1.jpg", "episodes": [
                  {"id": 9001, "episode_number": 1, "name": "Arrival", "overview": "A ship lands.", "air_date": "2010-04-17", "vote_average": 7.5, "runtime": 58, "still_path": "/harbor-e1.jpg",
                   "guest_stars": [{"id": 71, "name": "Guest One", "character": "Sailor", "order": 0}], "crew": [{"id": 72, "name": "Tim Director", "job": "Director"}]},
                  {"id": 9002, "episode_number": 2, "name": "Departure", "overview": "A ship leaves.", "air_date": "2026-12-06", "vote_average": 7.1, "runtime": 57, "still_path": "/harbor-e2.jpg"}]}
                """)
            .Json("/3/tv/2000", """
                {"id": 2000, "name": "Lantern", "original_name": "Lantern", "overview": "Light in the dark.", "first_air_date": "2015-01-01",
                 "vote_average": 6.4, "status": "Ended", "original_language": "en", "genres": [{"id": 9648, "name": "Mystery"}], "external_ids": {"tvdb_id": 555000},
                 "poster_path": "/lantern.jpg", "seasons": [{"season_number": 1, "name": "Season 1", "episode_count": 1, "air_date": "2015-01-01"}]}
                """)
            .Json("/3/tv/2000/season/1", """
                {"name": "Season 1", "air_date": "2015-01-01", "poster_path": "/lantern-s1.jpg",
                 "episodes": [{"id": 8001, "episode_number": 1, "name": "Spark", "overview": "It begins.", "air_date": "2015-01-01", "still_path": "/lantern-e1.jpg"}]}
                """)
            .Json("/3/tv/3000", """
                {"id": 3000, "name": "Quarry", "original_name": "Quarry", "overview": "Stone by stone.", "first_air_date": "2016-01-01",
                 "original_language": "en", "genres": [], "external_ids": {}, "poster_path": "/quarry.jpg", "seasons": []}
                """)
            .Json("/3/tv/1500", """
                {"id": 1500, "name": "Wanted Show", "first_air_date": "2020-01-01", "original_language": "en", "genres": [], "external_ids": {"tvdb_id": 150000},
                 "seasons": [{"season_number": 1, "name": "Season 1", "episode_count": 1, "air_date": "2020-01-01"},
                             {"season_number": 2, "name": "Season 2", "episode_count": 4, "air_date": "2099-01-01"}]}
                """)
            .Json("/3/tv/1500/season/1", """{"episodes": [{"id": 1, "episode_number": 1, "air_date": "2020-01-01"}]}""")
            .Json("/3/tv/1500/season/2", """{"episodes": [{"id": 2, "episode_number": 1, "air_date": "2099-01-01"}]}""");
        foreach (var image in Images)
            web.Bytes($"/t/p/original/{image}.jpg", FakeWeb.Png(40, 60, new SKColor((uint)(0xFF000000 + (image.Length * 0x050403)))));
        foreach (var photo in new[] { "keanu", "zendaya", "pacino", "kit" })
            web.Bytes($"/t/p/h632/{photo}.jpg", FakeWeb.Png(20, 30, SKColors.Beige));
        return web;
    }

    public const string MatrixNfo =
        """<movie><title>The Matrix NFO</title><uniqueid type="tmdb">603</uniqueid></movie>""";

    /// <summary>The Matrix NFO with another title and a plot, as a manager writes it while TMDB is off.</summary>
    public const string MatrixNfoChanged =
        """<movie><title>The Matrix Reworked</title><plot>From the NFO.</plot><uniqueid type="tmdb">603</uniqueid></movie>""";

    /// <summary>Names an actor TMDB knows with a photo, so the credits of this movie come from the file.</summary>
    public const string HeatNfo =
        """<movie><title>Heat</title><dateadded>2021-05-06 07:08:09</dateadded><actor><name>Al Pacino</name><role>Hanna</role><tmdbid>1158</tmdbid></actor><uniqueid type="tmdb">949</uniqueid></movie>""";

    /// <summary>A movie only its NFO file describes.</summary>
    public const string CabinNfo =
        """<movie><title>Cabin</title><originaltitle>Huette</originaltitle><year>2003</year><plot>Family film.</plot><genre>Family</genre><tag>private</tag><actor><name>Aunt Mary</name><role>Herself</role></actor></movie>""";

    public const string HarborNfo =
        """<tvshow><title>Harbor NFO</title><uniqueid type="tmdb">1399</uniqueid></tvshow>""";

    public const string ArrivalNfo =
        """<episodedetails><title>Arrival NFO</title><uniqueid type="imdb">tt0009001</uniqueid></episodedetails>""";

    public const string LanternNfo = """<tvshow><title>Lantern</title><uniqueid type="tmdb">2000</uniqueid></tvshow>""";

    public const string QuarryNfo = """<tvshow><title>Quarry</title><uniqueid type="tmdb">3000</uniqueid></tvshow>""";

    /// <summary>
    /// A Plex server with a movie library and two show libraries. The episodes carry their own TMDB id with the order
    /// <c>tmdbAiring</c>, but numbers and paths that match nothing, so only the episode id finds them.
    /// </summary>
    public static PlexScenario Plex()
    {
        var plex = new PlexScenario();
        var server = plex.Server;
        void Own(string path, string body) => server.On(r =>
            r.Host == PlexFakeServer.Url.Host && r.Token == PlexScenario.OwnerToken && r.Path == path ? new PlexResponse(HttpStatusCode.OK, body) : null);
        Own("library/sections", """
            {"MediaContainer": {"size": 3, "Directory": [
              {"key": "1", "type": "movie", "title": "Movies", "createdAt": 1600000000},
              {"key": "2", "type": "show", "title": "Shows", "createdAt": 1600000000},
              {"key": "3", "type": "show", "title": "Series", "createdAt": 1600000000}]}}
            """);
        Own("library/sections/1/all", Entries(Movie("11", "603")));
        Own("library/sections/2/allLeaves", Entries(Episode("21", "2", "9001"), Episode("22", "2", "9002")));
        Own("library/sections/3/allLeaves", Entries(Episode("31", "3", "8001"), Episode("32", "3", "7001")));
        foreach (var section in new[] { "2", "3" })
            Own($"library/sections/{section}/prefs", """{"MediaContainer": {"Setting": [{"id": "showOrdering", "value": "tmdbAiring", "default": "tmdbAiring"}]}}""");
        Own("status/sessions/history/all", Entries());
        Watchlist(server);
        return plex;
    }

    /// <summary>The owner's watchlist: a title on the shelf (603) and one that is not (6602).</summary>
    private static void Watchlist(PlexFakeServer server)
    {
        void On(string host, string path, string body, string type = "application/json") =>
            server.On(r => r.Host == host && r.Path == path ? new PlexResponse(HttpStatusCode.OK, body, type) : null);
        On(PlexFakeServer.PlexTvHost, "api/v2/user", """{"id":1,"uuid":"owner-uuid","title":"Owner"}""");
        On(PlexFakeServer.PlexTvHost, "api/v2/friends", "[]");
        On(PlexFakeServer.PlexTvHost, "api/home/users", "<MediaContainer/>", "application/xml");
        On("discover.provider.plex.tv", "library/sections/watchlist/all",
            """{"MediaContainer":{"totalSize":2,"Metadata":[{"ratingKey":"w-a","type":"movie","watchlistedAt":1700000000},{"ratingKey":"w-b","type":"show","watchlistedAt":1700000100}]}}""");
        On("metadata.provider.plex.tv", "library/metadata/w-a",
            """{"MediaContainer":{"Metadata":[{"type":"movie","title":"The Matrix","year":1999,"Guid":[{"id":"imdb://tt0133093"},{"id":"tmdb://603"}]}]}}""");
        On("metadata.provider.plex.tv", "library/metadata/w-b",
            """{"MediaContainer":{"Metadata":[{"type":"show","title":"Not here","year":2021,"Guid":[{"id":"tmdb://6602"}]}]}}""");
    }

    private static string Entries(params JsonObject[] entries) =>
        new JsonObject { ["MediaContainer"] = new JsonObject { ["size"] = entries.Length, ["Metadata"] = new JsonArray([.. entries]) } }.ToJsonString();

    private static JsonObject Movie(string ratingKey, string tmdb) => Entry("movie", ratingKey, tmdb);

    private static JsonObject Episode(string ratingKey, string section, string tmdb)
    {
        var entry = Entry("episode", ratingKey, tmdb);
        entry["grandparentRatingKey"] = "show-" + section;
        entry["parentIndex"] = 1;
        entry["index"] = 70 + int.Parse(ratingKey, System.Globalization.CultureInfo.InvariantCulture);
        return entry;
    }

    private static JsonObject Entry(string type, string ratingKey, string tmdb) => new()
    {
        ["ratingKey"] = ratingKey, ["type"] = type, ["guid"] = "plex://" + type + "/" + ratingKey, ["title"] = $"{type} {ratingKey}", ["addedAt"] = 1650000000,
        ["viewCount"] = 1, ["lastViewedAt"] = 1690000000, ["userRating"] = 8.0,
        ["Guid"] = new JsonArray(new JsonObject { ["id"] = "tmdb://" + tmdb }),
        ["Media"] = new JsonArray(new JsonObject { ["Part"] = new JsonArray(new JsonObject { ["file"] = $"/elsewhere/{ratingKey}.mkv" }) }),
    };
}
