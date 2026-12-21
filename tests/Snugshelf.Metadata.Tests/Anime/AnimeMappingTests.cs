using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Metadata.Anime;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Tests.Anime;

/// <summary>Fribb mapping file (D155 (j)): shapes of <c>themoviedb_id</c>, last good file on a failed download, resolving a season.</summary>
public sealed class AnimeMappingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Fixture = """
        [
          {"anilist_id": 1, "mal_id": 1, "themoviedb_id": {"tv": 30991}, "type": "TV"},
          {"anilist_id": 2, "themoviedb_id": {"movie": [149, 150]}, "type": "MOVIE"},
          {"anilist_id": 3, "themoviedb_id": 4242},
          {"anilist_id": 4, "type": "OVA"},
          {"anilist_id": 5, "themoviedb_id": {"movie": []}},
          {"anilist_id": 6, "themoviedb_id": {"tv": 0}},
          {"anilist_id": 1, "themoviedb_id": {"tv": 99}},
          {"mal_id": 7, "themoviedb_id": {"tv": 7}}
        ]
        """;

    private static MemoryStream Text(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task The_tv_object_the_movie_array_and_a_plain_number_are_read()
    {
        using var cache = new TempCache();
        var store = new AnimeMappingStore(cache.Settings);

        Assert.Equal(3, await store.ReplaceAsync(Text(Fixture), Ct));
        var map = await store.MapAsync(Ct);

        Assert.Equal(3, map.Count);
        Assert.Equal(new AnimeTmdbId(DiscoverKind.Show, "30991"), map[1]);
        Assert.Equal(new AnimeTmdbId(DiscoverKind.Movie, "149"), map[2]);
        Assert.Equal(new AnimeTmdbId(null, "4242"), map[3]);
        Assert.True(File.Exists(Path.Combine(cache.Root, "anime", AnimeMappingStore.FileName)));
    }

    [Fact]
    public async Task Without_a_file_the_map_is_empty()
    {
        using var cache = new TempCache();

        Assert.Empty(await new AnimeMappingStore(cache.Settings).MapAsync(Ct));
    }

    [Theory]
    [InlineData("{\"anilist_id\": 1}")]
    [InlineData("[]")]
    [InlineData("[{\"anilist_id\": 9}]")]
    [InlineData("[{\"anilist_id\": 1, \"themoviedb_id\": {\"tv\": 5}")]
    [InlineData("<html>rate limited</html>")]
    public async Task A_broken_replacement_keeps_the_last_good_file(string broken)
    {
        using var cache = new TempCache();
        var store = new AnimeMappingStore(cache.Settings);
        await store.ReplaceAsync(Text(Fixture), Ct);

        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReplaceAsync(Text(broken), Ct));

        Assert.Equal(new AnimeTmdbId(DiscoverKind.Show, "30991"), (await store.MapAsync(Ct))[1]);
        Assert.Equal([AnimeMappingStore.FileName], Directory.GetFiles(store.Directory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_new_file_replaces_the_map_in_memory()
    {
        using var cache = new TempCache();
        var store = new AnimeMappingStore(cache.Settings);
        await store.ReplaceAsync(Text(Fixture), Ct);
        Assert.Equal(3, (await store.MapAsync(Ct)).Count);

        await store.ReplaceAsync(Text("""[{"anilist_id": 10, "themoviedb_id": {"tv": 1}}]"""), Ct);

        Assert.Equal([10], (await store.MapAsync(Ct)).Keys);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Not found")]
    [InlineData(HttpStatusCode.OK, "<html>maintenance</html>")]
    public async Task A_failed_download_fails_the_job_and_keeps_the_file(HttpStatusCode status, string body)
    {
        using var cache = new TempCache();
        var store = new AnimeMappingStore(cache.Settings);
        await store.ReplaceAsync(Text(Fixture), Ct);
        var answers = new RecordedAnswers().Then(status, body);
        var job = new AnimeMappingJob(new HandlerFactory(answers), store, NullLogger<AnimeMappingJob>.Instance);

        var error = await Assert.ThrowsAsync<JobFailedException>(() => job.DownloadAsync(Ct));

        Assert.Equal("metadata.provider_unavailable", error.Code);
        Assert.Equal(AnimeMappingJob.SourceUrl, Assert.Single(answers.Urls));
        Assert.Equal(3, (await store.MapAsync(Ct)).Count);
    }

    [Fact]
    public async Task A_good_download_replaces_the_file()
    {
        using var cache = new TempCache();
        var store = new AnimeMappingStore(cache.Settings);
        var job = new AnimeMappingJob(new HandlerFactory(new RecordedAnswers().Then(HttpStatusCode.OK, Fixture)), store, NullLogger<AnimeMappingJob>.Instance);

        Assert.Equal(3, await job.DownloadAsync(Ct));
        Assert.Equal(3, (await store.MapAsync(Ct)).Count);
    }

    [Fact]
    public async Task A_season_maps_through_fribb_searches_by_title_and_exact_year_drops_and_merges()
    {
        var handler = new StubHandler()
            .On("/3/tv/30991", """{"id": 30991, "name": "Mapped", "first_air_date": "2026-10-03", "poster_path": "/m.jpg", "vote_average": 8.1, "vote_count": 40}""")
            .On("/3/movie/149", """{"id": 149, "title": "Film", "release_date": "2027-01-20"}""")
            .On("/3/tv/4242", """{"id": 4242, "name": "Plain", "first_air_date": "2027-01-04"}""")
            .On("/3/search/tv", """{"results": [{"id": 77, "name": "Searched", "first_air_date": "2026-01-01"}, {"id": 78, "name": "Searched", "first_air_date": "2027-01-06"}, {"id": 79, "name": "Other", "first_air_date": "2027-01-06"}]}""");
        var client = new TmdbClient(new HttpClient(handler), "key", new ImmediateTimeProvider());
        var map = new Dictionary<int, AnimeTmdbId>
        {
            [1] = new(DiscoverKind.Show, "30991"),
            [2] = new(DiscoverKind.Movie, "149"),
            [3] = new(null, "4242"),
            [9] = new(DiscoverKind.Show, "30991"),
        };
        AniListEntry[] entries =
        [
            new(1, "Mapped", null, "TV", 2026),
            new(5, "Searched", "Sagashita", "TV", 2027),
            new(2, null, "Eiga", "MOVIE", 2027),
            new(6, "Searched", null, "TV", 2025),
            new(3, "Plain", null, "ONA", 2027),
            new(9, "Mapped again", null, "TV", 2027),
            new(10, "Clip", null, "MUSIC", 2027),
            new(11, "No year", null, "TV", null),
        ];

        var items = await AnimeSeasonService.ResolveAsync(client, entries, map, "en-US", Ct);

        Assert.Equal(
            [(DiscoverKind.Show, "30991"), (DiscoverKind.Show, "78"), (DiscoverKind.Movie, "149"), (DiscoverKind.Show, "4242")],
            items.Select(i => (i.Kind, i.TmdbId)));
        Assert.Equal(["Mapped", "Searched", "Film", "Plain"], items.Select(i => i.Title));
        Assert.Equal(2027, items[1].Year);
        Assert.Equal(81, items[0].Rating);
        Assert.DoesNotContain(handler.Requests, r => r.RequestUri!.Query.Contains("Clip", StringComparison.Ordinal));
    }
}
