using System.Collections.Concurrent;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Home;

/// <summary>
/// Candidate cache of the random home carousel (D154) on both providers: the cached candidates equal
/// <see cref="FeaturedHub.CandidatesAsync"/> for every kind of viewer, and every write path that changes the candidate set
/// or a rating reaches the next read without a restart. Each write-path test reads the cache before the write, so a
/// missing invalidation shows as a stale set.
/// </summary>
public sealed class FeaturedCandidateCacheTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly ItemViewer Admin = ItemViewer.Admin(Guid.Empty);

    private static ItemViewer Kid(params Guid[] libraries) => new(Guid.Empty, false, new HashSet<Guid>(libraries), 12, UnratedPolicy.Show);

    private static async Task<Guid[]> CachedAsync(IServiceProvider services, ItemViewer viewer, params Guid[] libraries) =>
        [.. (await services.GetRequiredService<IFeaturedCandidateCache>().CandidatesAsync(viewer, libraries, Ct)).Order()];

    /// <summary>The cache, the database query and the literal expectation agree.</summary>
    private static async Task AssertCandidatesAsync(IServiceProvider services, ItemViewer viewer, Guid[] libraries, params Guid[] expected)
    {
        Guid[] fromDatabase;
        await using (var db = await services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct))
            fromDatabase = [.. (await FeaturedHub.CandidatesAsync(db, services.GetRequiredService<IItemKinds>(), viewer, libraries, Ct)).Order()];
        Guid[] sorted = [.. expected.Order()];
        Assert.Equal(sorted, fromDatabase);
        var cached = await CachedAsync(services, viewer, libraries);
        Assert.Equal(sorted, cached);
    }

    private static async Task<ItemViewer> ViewerAsync(ItemHost host, Guid user) =>
        (await host.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(user, Ct))!;

    private static async Task<Guid> UserAsync(ItemHost host, Guid[] libraries, object? restrictions = null)
    {
        var user = await BrowseSeed.UserAsync(host, libraries);
        if (restrictions is not null)
            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{user}", restrictions)).StatusCode);
        return user;
    }

    private static async Task<Guid> AddAsync(ItemHost host, Guid library, SeedItem seed) => (await BrowseSeed.AddAsync(host, library, seed))[0].Id;

    private static async Task<HomeHubView?> FeaturedAsync(ItemHost host, Guid? user = null) =>
        (await host.ReadAsync<HomeView>(await host.SendAsync(HttpMethod.Get, "/home?seed=1", userId: user))).Hubs.SingleOrDefault(h => h.Key == FeaturedHub.Key);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cached_candidates_equal_the_database_query_for_every_viewer(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = (await host.CreateLibraryAsync("A", ItemHost.Movies, host.Folder("a"))).Id;
        var b = (await host.CreateLibraryAsync("B", ItemHost.Movies, host.Folder("b"))).Id;
        var unrated = await AddAsync(host, a, new SeedItem("Unrated"));
        var six = await AddAsync(host, a, new SeedItem("Six", AgeRating: 6));
        var twelve = await AddAsync(host, a, new SeedItem("Twelve", AgeRating: 12));
        var sixteen = await AddAsync(host, a, new SeedItem("Sixteen", AgeRating: 16));
        var eighteen = await AddAsync(host, a, new SeedItem("Eighteen", AgeRating: 18));
        var other = await AddAsync(host, b, new SeedItem("Other", AgeRating: 6));
        var removed = DateTimeOffset.UtcNow;

        // S1: the visible season holds only a too-high episode, the visible episode sits in a too-high season.
        var s1 = await AddAsync(host, a, new SeedItem("S1", VideoKinds.Show, AgeRating: 6));
        var s1a = await AddAsync(host, a, new SeedItem("S1 A", VideoKinds.Season, ParentId: s1, Index: 1, AgeRating: 6));
        await AddAsync(host, a, new SeedItem("S1 A E1", VideoKinds.Episode, ParentId: s1a, Index: 1, AgeRating: 18));
        var s1b = await AddAsync(host, a, new SeedItem("S1 B", VideoKinds.Season, ParentId: s1, Index: 2, AgeRating: 16));
        await AddAsync(host, a, new SeedItem("S1 B E1", VideoKinds.Episode, ParentId: s1b, Index: 1, AgeRating: 6));
        var s2 = await AddAsync(host, a, new SeedItem("S2", VideoKinds.Show, AgeRating: 6));
        var s2a = await AddAsync(host, a, new SeedItem("S2 A", VideoKinds.Season, ParentId: s2, Index: 1, AgeRating: 6));
        var s2e1 = await AddAsync(host, a, new SeedItem("S2 A E1", VideoKinds.Episode, ParentId: s2a, Index: 1, AgeRating: 6));
        await AddAsync(host, a, new SeedItem("S2 A E2", VideoKinds.Episode, ParentId: s2a, Index: 2, AgeRating: 18));
        var s3 = await AddAsync(host, a, new SeedItem("S3", VideoKinds.Show, AgeRating: 6));
        var s3a = await AddAsync(host, a, new SeedItem("S3 A", VideoKinds.Season, ParentId: s3, Index: 1, AgeRating: 6));
        await AddAsync(host, a, new SeedItem("S3 A E1", VideoKinds.Episode, ParentId: s3a, Index: 1, AgeRating: 6, RemovedAt: removed));
        var s4 = await AddAsync(host, a, new SeedItem("S4", VideoKinds.Show, AgeRating: 6));
        var s4a = await AddAsync(host, a, new SeedItem("S4 A", VideoKinds.Season, ParentId: s4, Index: 1, AgeRating: 6, RemovedAt: removed));
        await AddAsync(host, a, new SeedItem("S4 A E1", VideoKinds.Episode, ParentId: s4a, Index: 1, AgeRating: 6));

        var shown = await ViewerAsync(host, await UserAsync(host, [a, b], new { maxAge = 12, unratedPolicy = "show" }));
        var hidden = await ViewerAsync(host, await UserAsync(host, [a, b], new { maxAge = 12, unratedPolicy = "hide" }));
        var onlyA = await ViewerAsync(host, await UserAsync(host, [a]));
        var none = await ViewerAsync(host, await host.AddUserAsync());
        var admin = await ViewerAsync(host, host.AdminId);
        var services = host.Host.Services;
        Guid[] both = [a, b];

        await AssertCandidatesAsync(services, admin, both, unrated, six, twelve, sixteen, eighteen, other, s1, s2);
        await AssertCandidatesAsync(services, shown, both, unrated, six, twelve, other, s2);
        await AssertCandidatesAsync(services, hidden, both, six, twelve, other, s2);
        await AssertCandidatesAsync(services, onlyA, both, unrated, six, twelve, sixteen, eighteen, s1, s2);
        await AssertCandidatesAsync(services, none, both);

        // Without a rating S2's allowed episode is unrated: hidden for "hide". A direct write publishes nothing, so invalidate by hand.
        await using (var db = await host.ContextAsync())
            await db.Items.Where(i => i.Id == s2e1).ExecuteUpdateAsync(s => s.SetProperty(i => i.AgeRating, (int?)null).SetProperty(i => i.EffectiveAgeRating, (int?)null), Ct);
        services.GetRequiredService<IFeaturedCandidateCache>().Invalidate(a);
        await AssertCandidatesAsync(services, hidden, both, six, twelve, other);
        await AssertCandidatesAsync(services, shown, both, unrated, six, twelve, other, s2);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_add_remove_and_reactivate_reach_the_next_read(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(ItemHost.Movies, "US", root);
        ReactivationHarness.WriteMovie(root, "Alpha (2010)");
        await h.ScanAsync(library.Id);
        var alpha = Assert.Single(await h.TopsAsync(library.Id)).Id;
        await AssertCandidatesAsync(h.Host.Services, Admin, [library.Id], alpha);

        var betaFolder = ReactivationHarness.WriteMovie(root, "Beta (2011)");
        await h.ScanAsync(library.Id);
        var beta = Assert.Single(await h.TopsAsync(library.Id), i => i.Id != alpha).Id;
        await AssertCandidatesAsync(h.Host.Services, Admin, [library.Id], alpha, beta);

        Directory.Delete(betaFolder, recursive: true);
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        await AssertCandidatesAsync(h.Host.Services, Admin, [library.Id], alpha, beta);
        h.Time.Advance(TimeSpan.FromDays(8));
        await h.ScanAsync(library.Id);
        Assert.NotNull((await h.ItemAsync(beta))!.RemovedAt);
        await AssertCandidatesAsync(h.Host.Services, Admin, [library.Id], alpha);

        ReactivationHarness.WriteMovie(root, "Beta (2011)");
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        Assert.Null((await h.ItemAsync(beta))!.RemovedAt);
        await AssertCandidatesAsync(h.Host.Services, Admin, [library.Id], alpha, beta);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_that_rates_an_item_reaches_the_next_read(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(ItemHost.Movies, "US", root);
        var folder = ReactivationHarness.WriteMovie(root, "Gamma (2012)", "<movie><title>Gamma</title></movie>");
        await h.ScanAsync(library.Id);
        var gamma = Assert.Single(await h.TopsAsync(library.Id)).Id;
        await AssertCandidatesAsync(h.Host.Services, Kid(library.Id), [library.Id], gamma);

        await File.WriteAllTextAsync(Path.Combine(folder, "Gamma (2012).nfo"), "<movie><title>Gamma</title><mpaa>US:R</mpaa></movie>", Ct);
        await h.RefreshAsync(gamma);

        Assert.Equal(18, (await h.ItemAsync(gamma))!.EffectiveAgeRating);
        await AssertCandidatesAsync(h.Host.Services, Kid(library.Id), [library.Id]);
        await AssertCandidatesAsync(h.Host.Services, Admin, [library.Id], gamma);
    }

    /// <summary>Reads the cache inside the merge transaction, so the cache holds the source until the merge is announced.</summary>
    private sealed class CacheReadingMergeParticipant(IServiceProvider services) : IItemMergeParticipant
    {
        public ConcurrentQueue<Guid[]> Seen { get; } = new();

        public string Module => "cache-probe";

        public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) => Task.FromResult<PurgeRefusal?>(null);

        public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(merge);
            Seen.Enqueue(await CachedAsync(services, Admin, merge.LibraryId));
            return new PurgeCounters();
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_merge_reaches_the_next_read(DatabaseKind kind)
    {
        await using var h = await ReactivationHarness.StartAsync(kind, postgres, s => s.AddSingleton<IItemMergeParticipant, CacheReadingMergeParticipant>());
        var root = h.Folder("movies");
        var library = await h.CreateLibraryAsync(ItemHost.Movies, "US", root);
        var nfo = ReactivationHarness.MovieNfo("Film", ("tmdb", "100"));
        var folder = ReactivationHarness.WriteMovie(root, "Film (2010)", nfo);
        await h.ScanAsync(library.Id);
        var old = Assert.Single(await h.TopsAsync(library.Id)).Id;
        Directory.Delete(folder, recursive: true);
        h.Time.Advance(TimeSpan.FromHours(1));
        await h.ScanAsync(library.Id);
        h.Time.Advance(TimeSpan.FromDays(8));
        await h.ScanAsync(library.Id);
        await AssertCandidatesAsync(h.Host.Services, Admin, [library.Id]);

        h.Time.Advance(TimeSpan.FromDays(1));
        ReactivationHarness.WriteMovie(root, "Film (2010) Remux", nfo);
        await h.ScanAsync(library.Id);

        var probe = h.Host.Services.GetServices<IItemMergeParticipant>().OfType<CacheReadingMergeParticipant>().Single();
        var source = Assert.Single(Assert.Single(probe.Seen));
        Assert.NotEqual(old, source);
        Assert.Null(await h.ItemAsync(source));
        await AssertCandidatesAsync(h.Host.Services, Admin, [library.Id], old);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_editor_rating_change_reaches_the_next_read(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        var movie = await AddAsync(host, library, new SeedItem("Movie"));
        var kept = await AddAsync(host, library, new SeedItem("Kept", AgeRating: 6));
        await AssertCandidatesAsync(host.Host.Services, Kid(library), [library], movie, kept);

        await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Patch, $"/items/{movie}", new { contentRating = "US:R" }));

        await AssertCandidatesAsync(host.Host.Services, Kid(library), [library], kept);
    }

    private static string TmdbMovie(int id, string certification) =>
        $$$"""{"id":{{{id}}},"title":"Title {{{id}}}","release_dates":{"results":[{"iso_3166_1":"US","release_dates":[{"certification":"{{{certification}}}"}]}]}}""";

    private static async Task<Guid> TmdbMovieAsync(ItemHost host, Guid library, string title, int tmdbId)
    {
        var movie = await host.AddItemAsync(library, VideoKinds.Movie, title);
        await using var db = await host.ContextAsync();
        db.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = tmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        await db.SaveChangesAsync(Ct);
        return movie.Id;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_fix_match_identity_change_reaches_the_next_read(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", TmdbMovie(603, "PG-13")).Json("/3/movie/604", TmdbMovie(604, "R"));
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var library = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        var movie = await TmdbMovieAsync(host, library, "Matrix", 603);
        await host.RefreshItemAsync(movie);
        await AssertCandidatesAsync(host.Host.Services, Kid(library), [library], movie);

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Post, $"/items/{movie}/match", new { provider = "tmdb", value = "604" }), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        await AssertCandidatesAsync(host.Host.Services, Kid(library), [library]);
        await AssertCandidatesAsync(host.Host.Services, Admin, [library], movie);
    }

    /// <summary>Fails the second <c>library-delete</c> batch with items, so the first 500 leaves are gone for good.</summary>
    private sealed class SecondBatchFails : IItemPurgeParticipant
    {
        private int _batches;

        public string Module => "second-batch-fails";

        public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) => Task.FromResult<PurgeRefusal?>(null);

        public Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(batch);
            if (batch.Reason == PurgeReason.LibraryDelete && batch.ItemIds.Count > 0 && Interlocked.Increment(ref _batches) == 2)
                throw new InvalidOperationException("disk full");
            return Task.FromResult(new PurgeCounters());
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_and_cancel_delete_after_a_partial_purge_reach_the_next_read(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IItemPurgeParticipant, SecondBatchFails>());
        var library = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        var all = await BrowseSeed.AddAsync(host, library, [.. Enumerable.Range(1, ItemPurger.LibraryBatchSize + 3).Select(n => new SeedItem($"M{n}"))]);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/users/me/home-carousel", new { mode = "random", libraryIds = new[] { library } })).StatusCode);
        await AssertCandidatesAsync(host.Host.Services, Admin, [library], [.. all.Select(i => i.Id)]);
        Assert.Equal(FeaturedHub.Limit, (await FeaturedAsync(host))!.Items.Count);

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library}"), HttpStatusCode.Accepted);
        await AssertCandidatesAsync(host.Host.Services, Admin, [library]);
        Assert.Null(await FeaturedAsync(host));
        await host.WaitForJobAsync(accepted.JobId, JobState.Failed);

        Guid[] remaining;
        await using (var db = await host.ContextAsync())
            remaining = [.. await db.Items.Where(i => i.LibraryId == library).Select(i => i.Id).ToListAsync(Ct)];
        Assert.Equal(3, remaining.Length);
        // The scan cancel-delete enqueues waits for this lock, so the read below sees the library before any scan event.
        await using (await host.Host.Services.GetRequiredService<IJobLock>().AcquireAllAsync([JobLockKeys.Scan(library)], Ct))
        {
            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, $"/libraries/{library}/cancel-delete")).StatusCode);
            await AssertCandidatesAsync(host.Host.Services, Admin, [library], remaining);
            Assert.Equal([.. remaining.Order()], (await FeaturedAsync(host))!.Items.Select(i => i.Id).Order());
        }
    }

    /// <summary><see cref="IJobContext"/> of a library refresh with default parameters, run directly with the test's token.</summary>
    private sealed class LibraryRefreshContext(Guid libraryId) : IJobContext
    {
        public Guid JobId { get; } = Guid.CreateVersion7();

        public string? TargetType => JobTargetTypes.Library;

        public Guid? TargetId => libraryId;

        public string Parameters => "{}";

        public TParameters ReadParameters<TParameters>() => (TParameters)(object)new MetadataRefreshJobParameters();

        public void ReportProgress(double progress)
        {
        }

        public void SetResult(IReadOnlyDictionary<string, long> counters)
        {
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_refresh_cancelled_after_a_committed_rating_change_still_reaches_the_next_read(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", TmdbMovie(603, "R")).Json("/3/movie/604", TmdbMovie(604, "R"));
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var library = (await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"))).Id;
        var first = await TmdbMovieAsync(host, library, "A movie", 603);
        var second = await TmdbMovieAsync(host, library, "B movie", 604);
        await AssertCandidatesAsync(host.Host.Services, Kid(library), [library], first, second);

        using var cancel = new CancellationTokenSource();
        web.OnRequest = async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/3/movie/604")
                await cancel.CancelAsync();
        };
        var handler = host.Host.Services.GetServices<IJobHandler>().OfType<MetadataRefreshJobHandler>().Single();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handler.RunAsync(new LibraryRefreshContext(library), cancel.Token));

        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(18, await db.Items.Where(i => i.Id == first).Select(i => i.EffectiveAgeRating).SingleAsync(Ct));
            Assert.Null(await db.Items.Where(i => i.Id == second).Select(i => i.EffectiveAgeRating).SingleAsync(Ct));
        }
        await AssertCandidatesAsync(host.Host.Services, Kid(library), [library], second);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_library_access_change_reaches_the_next_hub_call(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var a = (await host.CreateLibraryAsync("A", ItemHost.Movies, host.Folder("a"))).Id;
        var b = (await host.CreateLibraryAsync("B", ItemHost.Movies, host.Folder("b"))).Id;
        Guid[] inA = [await AddAsync(host, a, new SeedItem("A1")), await AddAsync(host, a, new SeedItem("A2"))];
        Guid[] inB = [await AddAsync(host, b, new SeedItem("B1")), await AddAsync(host, b, new SeedItem("B2"))];
        var user = await BrowseSeed.UserAsync(host, a, b);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, "/users/me/home-carousel", new { mode = "random", libraryIds = new[] { a, b } }, user)).StatusCode);
        Assert.Equal([.. inA.Concat(inB).Order()], (await FeaturedAsync(host, user))!.Items.Select(i => i.Id).Order());

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { a } })).StatusCode);

        Assert.Equal([.. inA.Order()], (await FeaturedAsync(host, user))!.Items.Select(i => i.Id).Order());
    }
}
