using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// The downloaded anime mapping (D155 (j)) seen from outside: the job loads it, the current season resolves AniList ids
/// through it, and a failed, broken or empty download keeps the last good one. Both providers.
/// </summary>
public sealed class AnimeMappingTests(PostgresFixture postgres)
{
    private const string MappingPath = "/Fribb/anime-lists/master/anime-list-full.json";

    /// <summary>Neither title is found by a TMDB search, so only the mapping resolves them.</summary>
    private const string Season = """
        {"data": {"Page": {"pageInfo": {"hasNextPage": false}, "media": [
          {"id": 1, "format": "TV", "title": {"english": "Unfindable Show", "romaji": null}, "startDate": {"year": 2026}},
          {"id": 2, "format": "MOVIE", "title": {"english": "Unfindable Movie", "romaji": null}, "startDate": {"year": 2026}}
        ]}}}
        """;

    private const string Mapping = """
        [{"anilist_id": 1, "themoviedb_id": {"tv": 1001}}, {"anilist_id": 2, "themoviedb_id": {"movie": [2001, 2002]}}]
        """;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_downloaded_mapping_resolves_the_season_and_survives_failed_broken_and_empty_downloads(DatabaseKind kind)
    {
        var web = new FakeWeb()
            .Json("/3/tv/1001", """{"id": 1001, "name": "Mapped Show", "first_air_date": "2026-10-01"}""")
            .Json("/3/movie/2001", """{"id": 2001, "title": "Mapped Movie", "release_date": "2026-10-02"}""");
        var download = new FakeWeb().Json(MappingPath, Mapping);
        await using var host = await ItemHost.StartAsync(kind, postgres,
            s => FakeProviders.Use(s, web, aniList: new FakeWeb().Json("/", Season), animeMapping: download));

        await FakeProviders.RunAnimeMappingAsync(host);
        Assert.Equal(["1001"], await SeasonAsync(host, "show"));
        Assert.Equal(["2001"], await SeasonAsync(host, "movie"));

        download.Down = true;
        await FakeProviders.RunAnimeMappingAsync(host, JobState.Failed);
        download.Down = false;
        download.Json(MappingPath, "[{");
        await FakeProviders.RunAnimeMappingAsync(host, JobState.Failed);
        download.Json(MappingPath, "[]");
        await FakeProviders.RunAnimeMappingAsync(host, JobState.Failed);
        Assert.Equal([MappingPath, MappingPath, MappingPath, MappingPath], download.Requests);

        // Another language is another season list, so it is resolved again with the mapping stored now.
        var saved = await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "de-DE" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(["1001"], await SeasonAsync(host, "show"));
        Assert.Equal(["2001"], await SeasonAsync(host, "movie"));
        Assert.Contains(web.Requests, r => r.StartsWith("/3/tv/1001?", StringComparison.Ordinal) && r.Contains("language=de-DE", StringComparison.Ordinal));
    }

    private static async Task<IEnumerable<string>> SeasonAsync(ItemHost host, string kind) =>
        (await host.ReadAsync<DiscoverView>(await host.SendAsync(HttpMethod.Get, $"/discover?category=anime&list=currentSeason&kind={kind}")))
        .Items.Select(i => i.CatalogueId.Key);
}
