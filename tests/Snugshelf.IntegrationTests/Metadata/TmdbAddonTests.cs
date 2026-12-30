using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Addons;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// The bundled addon <c>snugshelf.tmdb</c> on the real host: where its key comes from, that the key stays secret, and what
/// a TMDB or an AniList that is slow or never answers does to requests, a refresh and the current season. Both providers.
/// </summary>
public sealed class TmdbAddonTests(PostgresFixture postgres)
{
    private const string OldName = "Metadata:TmdbApiKey";
    private const string OldKey = "0ld-k3y-value";
    private const string NewKey = "n3w-k3y-value";
    private const string Popular = "/discover?category=movies&list=popular";
    private const string Details = "/discover/movie/tmdb:603/details";

    private static readonly DateTimeOffset Start = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ItemHost> StartAsync(DatabaseKind kind, HttpMessageHandler web, TimeProvider clock, HttpMessageHandler? aniList = null,
        HttpMessageHandler? animeMapping = null) =>
        await AddonFixtures.StartAsync(await TestDatabase.CreateAsync(kind, postgres, Ct), s =>
        {
            FakeProviders.Use(s, web, aniList: aniList, animeMapping: animeMapping);
            s.AddSingleton(clock);
        });

    private static async Task<(HttpStatusCode Status, string Code)> ProblemAsync(HttpResponseMessage response) =>
        (response.StatusCode, await ItemHost.CodeAsync(response));

    private static (HttpStatusCode, string) Unavailable => (HttpStatusCode.ServiceUnavailable, MetadataRefreshJobHandler.ProviderUnavailableNotice);

    private static async Task<(Guid Library, Item Movie)> MatchedMovieAsync(ItemHost host)
    {
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Film");
        await using var db = await host.ContextAsync();
        db.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = TransitionalCatalogue.TmdbProviderId, Value = "603" });
        await db.SaveChangesAsync(Ct);
        return (library.Id, movie);
    }

    private static async Task<Guid> EnqueueRefreshAsync(ItemHost host, Guid library) =>
        (await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(
            JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, library, new MetadataRefreshJobParameters()), Ct)).JobId;

    private static async Task<IEnumerable<string>> TitlesAsync(ItemHost host, HttpResponseMessage response) =>
        (await host.ReadAsync<DiscoverView>(response)).Items.Select(i => i.CatalogueId.ToString());

    [Theory]
    [InlineData(DatabaseKind.Postgres, "old", null, OldKey)]
    [InlineData(DatabaseKind.Sqlite, "old", null, OldKey)]
    [InlineData(DatabaseKind.Postgres, "old file", null, OldKey)]
    [InlineData(DatabaseKind.Sqlite, "old file", null, OldKey)]
    [InlineData(DatabaseKind.Postgres, null, "new", NewKey)]
    [InlineData(DatabaseKind.Sqlite, null, "new", NewKey)]
    [InlineData(DatabaseKind.Postgres, "old", "new", NewKey)]
    [InlineData(DatabaseKind.Sqlite, "old", "new", NewKey)]
    [InlineData(DatabaseKind.Postgres, null, null, null)]
    [InlineData(DatabaseKind.Sqlite, null, null, null)]
    public async Task Tmdb_is_asked_with_the_key_of_the_new_name_else_of_the_old_one_and_is_inactive_without_a_key(
        DatabaseKind kind, string? old, string? current, string? expected)
    {
        var web = new FakeWeb().Json("/3/movie/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 603, "title": "The Matrix"}]}""");
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var settings = new List<(string, string?)>();
        if (old == "old")
            settings.Add((OldName, OldKey));
        if (old == "old file")
        {
            var file = Path.Combine(db.Root, "tmdb-value");
            await File.WriteAllTextAsync(file, OldKey + "\n", Ct);
            settings.Add((OldName + "_FILE", file));
        }
        if (current is not null)
            settings.Add((FakeProviders.KeySetting, NewKey));
        await using var host = await AddonFixtures.StartAsync(db, s => FakeProviders.Use(s, web, withTmdb: false), [.. settings]);

        var response = await host.SendAsync(HttpMethod.Get, Popular);

        if (expected is null)
        {
            Assert.Equal((HttpStatusCode.Conflict, CatalogueErrors.FeatureUnavailable), await ProblemAsync(response));
            Assert.Empty(web.Requests);
            return;
        }
        Assert.Equal(["tmdb:603"], await TitlesAsync(host, response));
        Assert.EndsWith("api_key=" + expected, Assert.Single(web.Requests), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_key_is_in_no_log_line_problem_job_or_notice_also_after_failed_calls(DatabaseKind kind)
    {
        var broken = false;
        var tried = new List<string>();
        var web = new FakeWeb().Json("/3/movie/popular", """{"page": 1, "total_pages": 1, "results": [{"id": 603, "title": "The Matrix"}]}""");
        web.OnRequest = request =>
        {
            lock (tried)
                tried.Add(request.RequestUri!.ToString());
            return broken
                ? throw new HttpRequestException($"No connection for {request.RequestUri}", new IOException(request.RequestUri!.ToString()))
                : Task.CompletedTask;
        };
        await using var host = await AddonFixtures.StartAsync(await TestDatabase.CreateAsync(kind, postgres, Ct),
            s => FakeProviders.Use(s, web, withTmdb: false), (OldName, OldKey), ("Logging:MinimumLevel", "Debug"));
        var (library, movie) = await MatchedMovieAsync(host);

        Assert.Equal(["tmdb:603"], await TitlesAsync(host, await host.SendAsync(HttpMethod.Get, Popular)));
        broken = true;
        var written = new List<string>();
        foreach (var url in new[] { "/discover?category=movies&list=trending", Details, $"/items/{movie.Id}/match/candidates" })
        {
            var failed = await host.SendAsync(HttpMethod.Get, url);
            Assert.Equal((url, HttpStatusCode.ServiceUnavailable), (url, failed.StatusCode));
            written.Add(await failed.Content.ReadAsStringAsync(Ct));
        }
        written.Add(JsonSerializer.Serialize(await host.WaitForJobAsync(await EnqueueRefreshAsync(host, library))));
        written.Add(await (await host.SendAsync(HttpMethod.Get, "/addons")).Content.ReadAsStringAsync(Ct));
        await using var db = await host.ContextAsync();
        var notices = await db.AdminNotices.AsNoTracking().ToListAsync(Ct);
        written.AddRange(notices.Select(n => JsonSerializer.Serialize(n)));
        var log = host.Host.Logs.RenderedWithProperties().ToList();

        Assert.All(tried, address => Assert.Contains(OldKey, address, StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("TMDB is not reachable.", StringComparison.Ordinal));
        Assert.Equal([MetadataRefreshJobHandler.ProviderUnavailableNotice], notices.Select(n => n.Code));
        Assert.DoesNotContain(written.Concat(log), l => l.Contains(OldKey, StringComparison.Ordinal));
        Assert.DoesNotContain(written.Concat(log), l => l.Contains("api.themoviedb.org", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_tmdb_that_never_answers_makes_details_and_search_503_within_six_seconds(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(Start);
        var web = new SilentWeb();
        await using var host = await StartAsync(kind, web, clock);
        var (_, movie) = await MatchedMovieAsync(host);

        foreach (var url in new[] { Details, $"/items/{movie.Id}/match/candidates" })
        {
            var asked = clock.GetUtcNow();
            var answer = host.SendAsync(HttpMethod.Get, url);
            await web.AskedAsync(Ct);
            clock.Advance(TimeSpan.FromSeconds(4.6));

            Assert.Equal(Unavailable, await ProblemAsync(await answer.WaitAsync(ItemHost.Wait, Ct)));
            Assert.True(clock.GetUtcNow() - asked < TimeSpan.FromSeconds(6));
        }

        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_with_a_tmdb_that_never_answers_keeps_ids_and_values_and_names_the_library(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(Start);
        var web = new SilentWeb();
        await using var host = await StartAsync(kind, web, clock);
        var (library, movie) = await MatchedMovieAsync(host);
        await using (var db = await host.ContextAsync())
            await db.Items.Where(i => i.Id == movie.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.Summary, "Kept").SetProperty(i => i.Year, 1999), Ct);

        var job = host.WaitForJobAsync(await EnqueueRefreshAsync(host, library));
        // Each provider call is two tries: the first ends after 15 s, the second with the call after 28 s, before the host's 30 s.
        for (var asked = web.AskedAsync(Ct); await Task.WhenAny(job, asked) != job; asked = web.AskedAsync(Ct))
        {
            await asked;
            clock.Advance(TimeSpan.FromSeconds(web.Tries % 2 == 1 ? 15 : 13.5));
        }
        await job;

        Assert.True(web.Tries > 0);
        Assert.Equal(library.ToString(), Assert.Single(await host.NoticesAsync(MetadataRefreshJobHandler.ProviderUnavailableNotice)).Scope);
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
        await using var check = await host.ContextAsync();
        var item = await check.Items.AsNoTracking().SingleAsync(i => i.Id == movie.Id, Ct);
        Assert.Equal(("Film", "Kept", 1999), (item.Title, item.Summary, item.Year));
        Assert.Equal([("tmdb", "603")], (await check.ExternalIds.AsNoTracking().Where(e => e.ItemId == movie.Id).ToListAsync(Ct)).Select(e => (e.Provider, e.Value)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_current_season_that_loads_longer_than_a_request_waits_answers_503_and_then_every_title_of_the_one_load(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(Start);
        using var asked = new SemaphoreSlim(0);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aniList = new FakeWeb().Json("/", """
            {"data": {"Page": {"pageInfo": {"hasNextPage": false}, "media": [
              {"id": 1, "format": "TV", "title": {"english": "First Show", "romaji": null}, "startDate": {"year": 2026}},
              {"id": 2, "format": "TV", "title": {"english": "Second Show", "romaji": null}, "startDate": {"year": 2026}},
              {"id": 3, "format": "MOVIE", "title": {"english": "Only Movie", "romaji": null}, "startDate": {"year": 2026}}
            ]}}}
            """);
        aniList.OnRequest = async _ =>
        {
            asked.Release();
            await held.Task;
        };
        var web = new FakeWeb()
            .Json("/3/tv/1001", """{"id": 1001, "name": "First Show", "first_air_date": "2026-10-01"}""")
            .Json("/3/tv/1002", """{"id": 1002, "name": "Second Show", "first_air_date": "2026-10-02"}""")
            .Json("/3/movie/2001", """{"id": 2001, "title": "Only Movie", "release_date": "2026-10-03"}""");
        var mapping = new FakeWeb().Json("/Fribb/anime-lists/master/anime-list-full.json", """
            [{"anilist_id": 1, "themoviedb_id": {"tv": 1001}}, {"anilist_id": 2, "themoviedb_id": {"tv": 1002}}, {"anilist_id": 3, "themoviedb_id": {"movie": [2001]}}]
            """);
        await using var host = await StartAsync(kind, web, clock, aniList, mapping);
        await FakeProviders.RunAnimeMappingAsync(host);
        Task<HttpResponseMessage> SeasonAsync(string content) => host.SendAsync(HttpMethod.Get, $"/discover?category=anime&list=currentSeason&kind={content}");

        var first = SeasonAsync("show");
        Assert.True(await asked.WaitAsync(ItemHost.Wait, Ct));
        clock.Advance(TimeSpan.FromSeconds(14.5));
        Assert.Equal(Unavailable, await ProblemAsync(await first.WaitAsync(ItemHost.Wait, Ct)));

        var second = SeasonAsync("show");
        clock.Advance(TimeSpan.FromSeconds(1));
        held.SetResult();

        Assert.Equal(["tmdb:1001", "tmdb:1002"], await TitlesAsync(host, await second.WaitAsync(ItemHost.Wait, Ct)));
        Assert.Equal(["tmdb:2001"], await TitlesAsync(host, await SeasonAsync("movie")));
        Assert.Equal((1, 3), (aniList.Calls, web.Calls));
        Assert.Empty(await host.NoticesAsync(AddonErrors.HandlerFailed));
    }

    /// <summary>A service that takes every request and never answers; only the cancellation of the caller ends one.</summary>
    private sealed class SilentWeb : HttpMessageHandler
    {
        private readonly SemaphoreSlim _asked = new(0);
        private int _tries;

        public int Tries => Volatile.Read(ref _tries);

        public async Task AskedAsync(CancellationToken cancellationToken) =>
            Assert.True(await _asked.WaitAsync(ItemHost.Wait, cancellationToken), "The provider was not called.");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _tries);
            _asked.Release();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("An endless wait ended.");
        }
    }
}
