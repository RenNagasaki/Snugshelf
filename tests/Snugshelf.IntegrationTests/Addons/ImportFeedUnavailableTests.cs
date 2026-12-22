using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// ADDONS.md 9.2 for <c>Fixtures.Full</c> disabled at a restart with <c>Fixtures.Library</c> still loaded (acceptance
/// criteria 8 and 12 of plan <c>m8-ext-import-feeds</c>). Feeds, checked as an admin because the <c>casts</c> type goes with
/// the addon: rows kept, fetch skipped, follow and play 409 <c>feature.unavailable</c>, the entry page without a Play
/// action, entries and states readable and writable, and 404 on every feed route for a non-admin follower. Import: the
/// stored <c>fullimport</c> source is listed unavailable, its run refused, the history sync unreachable, its data kept; the
/// self-import routes of a type not registered at this start answer <c>import.source_type_unknown</c>. Both providers.
/// </summary>
public sealed class ImportFeedUnavailableTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";
    private const string FullType = "org.example.full:fullimport";
    private const string PocketGuide = "Pocket Guide (2010)";

    private static readonly DateTimeOffset Start = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Stored(int FeedSources, int Follows, int Entries, int States, int SourceItems, int PlayEvents, int Runs);

    private sealed record Scene(
        ItemHost Host, Guid Casts, Guid Listener, Guid ListenerFollow, Guid FeedSourceId, Guid EpisodeOne, Guid EpisodeTwo,
        Guid ImportSourceId, Guid PocketGuideItem, FeedSource SourceBefore, Stored Before) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>
    /// Before the restart: a <c>casts</c> library the admin and a listener follow <c>feed:1</c> in (fetched: Episode 1 and 2,
    /// the listener watched Episode 1), and a movies library with "Pocket Guide" imported once from a <c>fullimport</c> source
    /// in parallel mode (owner mapped to the admin, one play). Then Full is disabled and the server starts again.
    /// </summary>
    private static async Task<Scene> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var clock = new FakeTimeProvider(Start);
        void Configure(IServiceCollection s) => s.AddSingleton<TimeProvider>(clock);
        var first = await AddonFixtures.StartAsync(db, Configure, ("Library:FileWatcher", "false"));

        var casts = (await first.ReadAsync<JsonObject>(await first.SendAsync(HttpMethod.Post, "/libraries", new { name = "Casts", type = "casts" }),
            HttpStatusCode.Created))["id"]!.GetValue<Guid>();
        var listener = await first.AddUserAsync();
        await using (var context = await first.ContextAsync())
        {
            context.UserLibraryAccess.Add(new UserLibraryAccess { UserId = listener, LibraryId = casts });
            await context.SaveChangesAsync(Ct);
        }
        using (var stored = await first.FullAsync(HttpMethod.Put, "feeds/1", new
        {
            title = "Morning cast",
            entries = new[] { new { entryId = "e1", title = "Episode 1", publishedAt = Start.AddDays(-2) }, new { entryId = "e2", title = "Episode 2", publishedAt = Start.AddDays(-1) } },
        }))
            Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);
        var listenerFollow = await first.ReadAsync<JsonObject>(await first.SendAsync(HttpMethod.Post, $"/libraries/{casts}/feeds", new { input = "feed:1" }, listener),
            HttpStatusCode.Created);
        await first.WaitForIdleAsync(JobKinds.FeedFetch);
        await first.ReadAsync<JsonObject>(await first.SendAsync(HttpMethod.Post, $"/libraries/{casts}/feeds", new { input = "feed:1" }), HttpStatusCode.Created);
        var feedSourceId = listenerFollow["feedSourceId"]!.GetValue<Guid>();
        Dictionary<string, Guid> entries;
        await using (var context = await first.ContextAsync())
            entries = await context.FeedEntries.AsNoTracking().ToDictionaryAsync(e => e.ExternalId, e => e.Id, Ct);
        await first.ReadAsync<JsonObject>(await first.SendAsync(HttpMethod.Put, $"/feeds/entries/{entries["feed-1.e1"]}/state", new { watched = true }, listener));

        var folder = first.Folder("movies");
        var movies = await first.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await using (var context = await first.ContextAsync())
            await context.LibraryFolders.ExecuteUpdateAsync(u => u.SetProperty(f => f.InitialScanCompletedAt, Start), Ct);
        var item = await first.AddItemAsync(movies.Id, VideoKinds.Movie, "Pocket Guide", file: Path.Combine(folder, PocketGuide, PocketGuide + ".mkv"));
        var source = await first.ReadAsync<JsonObject>(await first.SendAsync(HttpMethod.Post, "/import/sources", new
        {
            type = FullType, name = "Full", url = "http://full.example.org", token = "secret",
            pathMappings = new[] { new { from = "/fullimport/movies", to = folder } },
            libraries = new[] { new { sourceLibraryKey = "1", libraryId = movies.Id } },
            parallelMode = true,
        }), HttpStatusCode.Created);
        var sourceId = source["id"]!.GetValue<Guid>();
        await first.ReadAsync<JsonArray>(await first.SendAsync(HttpMethod.Put, $"/import/sources/{sourceId}/accounts",
            new { accounts = new[] { new { sourceAccountKey = "owner", userId = (Guid?)first.AdminId } } }));
        using (var states = await first.FullAsync(HttpMethod.Put, "import/states", new
        {
            accounts = new Dictionary<string, object[]>
            {
                ["owner"] =
                [
                    new
                    {
                        sourceItemKey = "1:pocket-guide", watched = true, watchedAt = Start.AddDays(-3), playCount = 1, lastPlayedAt = Start.AddDays(-3),
                        positionTicks = 0, rating = (int?)null, plays = new[] { new { sourceKey = "play-1", playedAt = Start.AddDays(-3) } },
                    },
                ],
            },
        }))
            Assert.Equal(HttpStatusCode.NoContent, states.StatusCode);
        var run = await first.ReadAsync<JsonObject>(await first.SendAsync(HttpMethod.Post, "/import/runs",
            new { importSourceId = sourceId, dryRun = false, watchlist = false }), HttpStatusCode.Accepted);
        await first.WaitForJobAsync(run["jobId"]!.GetValue<Guid>());

        var before = await StoredAsync(first, feedSourceId, sourceId);
        Assert.Equal(new Stored(FeedSources: 1, Follows: 2, Entries: 2, States: 1, SourceItems: 1, PlayEvents: 1, Runs: 1), before);
        FeedSource sourceBefore;
        await using (var context = await first.ContextAsync())
        {
            sourceBefore = await context.FeedSources.AsNoTracking().SingleAsync(Ct);
            await context.AddonStates.Where(s => s.AddonId == Full).ExecuteUpdateAsync(u => u.SetProperty(s => s.Enabled, false), Ct);
        }
        var host = await first.RestartAsync(Configure);
        return new Scene(host, casts, listener, listenerFollow["id"]!.GetValue<Guid>(), feedSourceId, entries["feed-1.e1"], entries["feed-1.e2"],
            sourceId, item.Id, sourceBefore, before);
    }

    private static async Task<Stored> StoredAsync(ItemHost host, Guid feedSourceId, Guid importSourceId)
    {
        await using var db = await host.ContextAsync();
        return new Stored(
            await db.FeedSources.CountAsync(Ct),
            await db.FeedFollows.CountAsync(f => f.FeedSourceId == feedSourceId, Ct),
            await db.FeedEntries.CountAsync(e => e.FeedSourceId == feedSourceId, Ct),
            await db.FeedEntryStates.CountAsync(s => s.SourceKind == Full, Ct),
            await db.ImportSourceItems.CountAsync(s => s.ImportSourceId == importSourceId && s.Status == ImportMatchStatus.Matched, Ct),
            await db.PlayEvents.CountAsync(e => e.ImportSourceId == importSourceId, Ct),
            await db.ImportRuns.CountAsync(r => r.ImportSourceId == importSourceId, Ct));
    }

    private static async Task<(HttpStatusCode Status, string Code)> CodeAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return (response.StatusCode, await ItemHost.CodeAsync(response));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Feeds_of_a_disabled_addon_keep_their_rows_skip_the_fetch_refuse_follow_and_play_and_hide_the_library_from_followers(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var host = scene.Host;
        var casts = scene.Casts;
        var listener = scene.Listener;

        var follows = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/libraries/{casts}/feeds"));
        var entries = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/libraries/{casts}/feeds/entries"));
        var state = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{scene.EpisodeTwo}/state", new { watched = true, positionSeconds = 30 }));
        var follow = await CodeAsync(host.SendAsync(HttpMethod.Post, $"/libraries/{casts}/feeds", new { input = "feed:2" }));
        var play = await CodeAsync(host.SendAsync(HttpMethod.Get, $"/feeds/entries/{scene.EpisodeTwo}/play"));
        var fetch = await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(FeedFetchJobParameters.For(null), Ct);
        var fetched = JsonNode.Parse((await host.WaitForJobAsync(fetch.JobId)).Result!)!;
        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.Admin(host.AdminId));
        var page = await kit.GetAsync($"feed-entry/{scene.EpisodeTwo}", KitCatalogue.Full, new KitUser(host.AdminId, Admin: true), "en");

        Assert.Equal([("Morning cast", Full, false)],
            follows["items"]!.AsArray().Select(f => ((string)f!["title"]!, (string)f["addonId"]!, (bool)f["available"]!)));
        Assert.Equal([("Episode 2", false), ("Episode 1", false)], entries["items"]!.AsArray().Select(e => ((string)e!["title"]!, (bool)e["watched"]!)));
        Assert.Equal((true, (int?)30), ((bool)state["watched"]!, (int?)state["positionSeconds"]));
        Assert.Equal((HttpStatusCode.Conflict, "feature.unavailable"), follow);
        Assert.Equal((HttpStatusCode.Conflict, "feature.unavailable"), play);
        Assert.Equal((0L, 0L, 0L), ((long)fetched["sources"]!, (long)fetched["fetched"]!, (long)fetched["new-entries"]!));
        Assert.Equal(["header", "actions", "unplayable"], page["sections"]!.AsArray().Select(s => (string)s!["id"]!));
        Assert.DoesNotContain("\"engine\"", page.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("Episode 2", (string)page["title"]!);

        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Get, $"/libraries/{casts}/feeds", userId: listener)));
        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Post, $"/libraries/{casts}/feeds", new { input = "feed:1" }, listener)));
        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Get, $"/libraries/{casts}/feeds/entries", userId: listener)));
        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"),
            await CodeAsync(host.SendAsync(HttpMethod.Delete, $"/libraries/{casts}/feeds/{scene.ListenerFollow}", userId: listener)));
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"),
            await CodeAsync(host.SendAsync(HttpMethod.Put, $"/feeds/entries/{scene.EpisodeOne}/state", new { watched = false }, listener)));
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Get, $"/feeds/entries/{scene.EpisodeOne}/play", userId: listener)));

        Assert.Equal(scene.Before with { States = scene.Before.States + 1 }, await StoredAsync(host, scene.FeedSourceId, scene.ImportSourceId));
        await using var db = await host.ContextAsync();
        var source = await db.FeedSources.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((scene.SourceBefore.LastFetchedAt, scene.SourceBefore.FetchState, 0), (source.LastFetchedAt, source.FetchState, source.FailedRuns));
        var listenerState = await db.FeedEntryStates.AsNoTracking().SingleAsync(s => s.UserId == listener, Ct);
        Assert.Equal(("feed-1.e1", (DateTimeOffset?)Start), (listenerState.ExternalId, listenerState.WatchedAt));
        Assert.Equal(1, await db.FeedFollows.CountAsync(f => f.Id == scene.ListenerFollow, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_import_source_of_a_disabled_addon_is_listed_unavailable_refuses_its_run_and_keeps_its_data_and_self_import_knows_no_such_type(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, postgres);
        var host = scene.Host;
        var id = scene.ImportSourceId;

        var listed = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, "/import/sources"));
        var run = await CodeAsync(host.SendAsync(HttpMethod.Post, "/import/runs", new { importSourceId = id, dryRun = false }));
        var pin = await CodeAsync(host.SendAsync(HttpMethod.Post, "/self-import/org.example.full%3Afullimport/pins"));
        var start = await CodeAsync(host.SendAsync(HttpMethod.Post, "/self-import/org.example.full%3Afullimport/jobs", new { session = "s", parts = new[] { "watchlist" } }));
        var types = await host.ReadAsync<JsonArray>(await host.SendAsync(HttpMethod.Get, "/import/source-types"));
        var synced = Assert.Single(await host.Host.Services.GetRequiredService<IHistorySync>().SyncItemsAsync([scene.PocketGuideItem], Ct));

        Assert.Equal([(FullType, false)], listed.Select(s => ((string)s!["type"]!, (bool)s["typeAvailable"]!)));
        Assert.Equal((HttpStatusCode.Conflict, "import.source_type_unavailable"), run);
        Assert.Equal((HttpStatusCode.NotFound, "import.source_type_unknown"), pin);
        Assert.Equal((HttpStatusCode.NotFound, "import.source_type_unknown"), start);
        Assert.Equal(["plex"], types.Select(t => (string)t!["type"]!));
        Assert.Equal((id, HistorySyncOutcome.Unreachable, 0), (synced.ImportSourceId, synced.Outcome, synced.Active.Count));
        Assert.Equal(scene.Before, await StoredAsync(host, scene.FeedSourceId, id));
        await using var db = await host.ContextAsync();
        var play = await db.PlayEvents.AsNoTracking().SingleAsync(e => e.ImportSourceId == id, Ct);
        Assert.Equal(("play-1", (Guid?)scene.PocketGuideItem, host.AdminId), (play.SourceKey, play.ItemId, play.UserId));
        Assert.Null((await db.ImportSources.AsNoTracking().SingleAsync(s => s.Id == id, Ct)).ArchivedAt);
    }
}
