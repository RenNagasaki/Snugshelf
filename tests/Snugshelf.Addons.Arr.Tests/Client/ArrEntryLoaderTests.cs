using System.Net;

namespace Snugshelf.Addons.Arr.Tests;

public sealed class ArrEntryLoaderTests
{
    private static readonly ArrServiceSettings Mapped = new()
    {
        PathMappings = [new PathMapping("/tv", "/media/tv"), new PathMapping("/movies", "/media/movies")],
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ArrInstanceConnection Instance(string kind, string? key = ArrFixture.ApiKey) => ArrConnections.Connect(ArrFixture.Service(kind, Mapped), key);

    [Fact]
    public async Task Radarr_gives_entries_and_files_from_one_call_placed_under_the_library_folders()
    {
        var arr = new ArrFixture();
        arr.Handler.On("/api/v3/movie", """
            [
              {"id":1,"title":"A","path":"/movies/A","monitored":true,"tmdbId":10,"imdbId":"tt1","hasFile":true,
               "movieFile":{"id":100,"movieId":1,"path":"/movies/A/a.mkv","size":5}},
              {"id":2,"title":"B","path":"/elsewhere/B","monitored":false,"tmdbId":0,"imdbId":"","hasFile":true,
               "movieFile":{"id":200,"movieId":2,"path":"/elsewhere/B/b.mkv","size":6}},
              {"id":3,"title":"C","path":"/movies/C","hasFile":false},
              {"id":4,"title":"D","path":"/movies/D","hasFile":true,"movieFile":{"id":400,"movieId":4,"size":7}}
            ]
            """);

        var loaded = await arr.Loader.LoadAsync(Instance("radarr"), ["/media/movies"], Ct);

        Assert.Equal((ArrInstanceState.Ok, null), (loaded.State, loaded.Code));
        Assert.Equal(
            [
                new ArrEntryIds(ArrEntryKind.Movie, 1, true, 10, null, "tt1", "/movies/A", "/media/movies/A"),
                new ArrEntryIds(ArrEntryKind.Movie, 2, false, null, null, null, "/elsewhere/B", null),
                new ArrEntryIds(ArrEntryKind.Movie, 3, false, null, null, null, "/movies/C", "/media/movies/C"),
                new ArrEntryIds(ArrEntryKind.Movie, 4, false, null, null, null, "/movies/D", "/media/movies/D"),
            ],
            loaded.Entries);
        Assert.Equal(
            [
                new ArrFile(100, 1, "/movies/A/a.mkv", "/media/movies/A/a.mkv", 5, null),
                new ArrFile(200, 2, "/elsewhere/B/b.mkv", null, 6, null),
            ],
            loaded.Files);
        Assert.Equal(["GET /api/v3/movie"], arr.Handler.Requests.Select(r => r.Line));
    }

    [Fact]
    public async Task Sonarr_gives_series_without_files_and_the_files_of_one_series_on_demand()
    {
        var arr = new ArrFixture();
        arr.Handler.On("/api/v3/series", """[{"id":11,"title":"N","path":"/tv/N","monitored":true,"tvdbId":35,"tmdbId":90}]""")
            .On("/api/v3/episodefile", """[{"id":101,"seasonNumber":1,"path":"/tv/N/1.mkv","size":9},{"id":102,"seriesId":11,"size":1}]""");

        var loaded = await arr.Loader.LoadAsync(Instance("sonarr"), ["/media/tv"], Ct);
        var files = await arr.Loader.LoadEpisodeFilesAsync(Instance("sonarr"), 11, ["/media/tv"], Ct);

        Assert.Equal([new ArrEntryIds(ArrEntryKind.Series, 11, true, 90, 35, null, "/tv/N", "/media/tv/N")], loaded.Entries);
        Assert.Empty(loaded.Files);
        Assert.Equal([new ArrFile(101, 11, "/tv/N/1.mkv", "/media/tv/N/1.mkv", 9, 1)], files);
        Assert.Equal(["GET /api/v3/series", "GET /api/v3/episodefile?seriesId=11"], arr.Handler.Requests.Select(r => r.Line));
    }

    [Fact]
    public async Task An_instance_that_fails_or_has_no_readable_key_has_its_state_and_code_and_no_entries()
    {
        var arr = new ArrFixture();
        arr.Handler.On("/api/v3/movie", "[]", HttpStatusCode.Unauthorized);

        var refused = await arr.Loader.LoadAsync(Instance("radarr"), ["/media/movies"], Ct);
        var keyless = await arr.Loader.LoadAsync(Instance("radarr", key: null), ["/media/movies"], Ct);

        Assert.Equal((ArrInstanceState.Unreachable, "arr.unauthorized", 0), (refused.State, refused.Code, refused.Entries.Count));
        Assert.Equal((ArrInstanceState.KeyUnreadable, "arr.api_key_unreadable", 0), (keyless.State, keyless.Code, keyless.Entries.Count));
        Assert.Single(arr.Handler.Requests);
    }

    [Fact]
    public async Task Resources_come_from_the_kind_and_an_unreadable_key_is_a_failure()
    {
        var arr = new ArrFixture();
        arr.Handler.On("/api/v3/movie", """[{"id":1}]""").On("/api/v3/series", """[{"id":2}]""");

        var movies = await arr.Loader.LoadResourcesAsync(Instance("radarr"), Ct);
        var series = await arr.Loader.LoadResourcesAsync(Instance("sonarr"), Ct);
        var failure = await Assert.ThrowsAsync<ArrApiException>(() => arr.Loader.LoadResourcesAsync(Instance("sonarr", key: null), Ct));

        Assert.Equal([1], movies.Movies.Select(m => m.Id));
        Assert.Empty(movies.Series);
        Assert.Equal([2], series.Series.Select(s => s.Id));
        Assert.Empty(series.Movies);
        Assert.Equal("arr.api_key_unreadable", failure.Code);
    }

    [Fact]
    public async Task Root_folders_are_mapped_without_a_library_and_null_when_the_instance_cannot_be_asked()
    {
        var arr = new ArrFixture();
        arr.Handler.On("/api/v3/rootfolder", """[{"id":1,"path":"/tv/","accessible":true},{"id":2,"path":"relative"},{"id":3,"path":"/other"},{"id":4}]""");

        Assert.Equal(["/media/tv", "/other"], (await arr.Loader.LoadRootFoldersAsync(Instance("sonarr"), Ct))!);
        Assert.Null(await arr.Loader.LoadRootFoldersAsync(Instance("sonarr", key: null), Ct));
        arr.Handler.On("/api/v3/rootfolder", "[]", HttpStatusCode.InternalServerError);
        Assert.Null(await arr.Loader.LoadRootFoldersAsync(Instance("sonarr"), Ct));
    }
}
