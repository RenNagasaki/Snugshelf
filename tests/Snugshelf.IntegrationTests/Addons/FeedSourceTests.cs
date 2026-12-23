using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notifications;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// <c>fullfeed</c> of <c>Fixtures.Full</c> end to end over HTTP with <c>Fixtures.Library</c> loaded (acceptance criterion 9 of
/// plan <c>m8-ext-import-feeds</c>): follows by input in <c>casts</c> libraries with the <c>feed-fetch</c> job they enqueue,
/// later fetches through the job scheduler, the <c>feed-entry</c> notifications, the entries list, states, play targets and
/// the codes of every follow answer. The clock is injected; the feed content comes from the fixture's store routes. Both
/// providers.
/// </summary>
public sealed class FeedSourceTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";

    private static readonly DateTimeOffset Start = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(db, AddonFixture.Library);
        await AddonFixtures.InstallAsync(db, AddonFixture.Full);
        var clock = new FakeTimeProvider(Start);
        return await AddonFixtures.StartAsync(db, s => s.AddSingleton<TimeProvider>(clock), ("Library:FileWatcher", "false"));
    }

    private static async Task<Guid> CastsAsync(ItemHost host, string name)
    {
        var created = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/libraries", new { name, type = "casts" }), HttpStatusCode.Created);
        return created["id"]!.GetValue<Guid>();
    }

    private static async Task<Guid> UserAsync(ItemHost host, params Guid[] libraries)
    {
        var user = await host.AddUserAsync();
        await using var context = await host.ContextAsync();
        context.UserLibraryAccess.AddRange(libraries.Select(l => new UserLibraryAccess { UserId = user, LibraryId = l }));
        await context.SaveChangesAsync(Ct);
        return user;
    }

    private static async Task FeedAsync(ItemHost host, int feed, object body)
    {
        using var response = await host.FullAsync(HttpMethod.Put, $"feeds/{feed}", body);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task EntryAsync(ItemHost host, int feed, string entryId, string title, DateTimeOffset publishedAt)
    {
        using var response = await host.FullAsync(HttpMethod.Put, $"feeds/{feed}/entries/{entryId}", new { title, publishedAt });
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task ModesAsync(ItemHost host, Dictionary<string, string> modes)
    {
        using var response = await host.FullAsync(HttpMethod.Put, "state", new { modes });
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private static Task<HttpResponseMessage> FollowAsync(ItemHost host, Guid library, Guid? user, object body) =>
        host.SendAsync(HttpMethod.Post, $"/libraries/{library}/feeds", body, user);

    private static async Task<JsonObject> FollowedAsync(ItemHost host, Guid library, Guid? user, string input, HttpStatusCode expected = HttpStatusCode.Created) =>
        await host.ReadAsync<JsonObject>(await FollowAsync(host, library, user, new { input }), expected);

    private static async Task<(HttpStatusCode Status, string Code, string? AddonCode, string? Detail)> ProblemAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        return (response.StatusCode, (string)body["code"]!, (string?)body["addonCode"], (string?)body["detail"]);
    }

    private static async Task<(HttpStatusCode Status, string Code)> CodeAsync(Task<HttpResponseMessage> request)
    {
        var (status, code, _, _) = await ProblemAsync(request);
        return (status, code);
    }

    /// <summary>Runs <c>feed-fetch</c> over every followed source through the scheduler and returns its counters.</summary>
    private static async Task<JsonObject> FetchAllAsync(ItemHost host)
    {
        var accepted = await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(FeedFetchJobParameters.For(null), Ct);
        var job = await host.WaitForJobAsync(accepted.JobId);
        return JsonNode.Parse(job.Result!)!.AsObject();
    }

    private static (long Sources, long Fetched, long Failed, long New, long Notifications) Counters(JsonObject result) =>
        ((long)result["sources"]!, (long)result["fetched"]!, (long)result["failed"]!, (long)result["new-entries"]!, (long)result["notifications"]!);

    private static async Task<List<FeedEntry>> EntriesAsync(ItemHost host, Guid source)
    {
        await using var db = await host.ContextAsync();
        return [.. (await db.FeedEntries.AsNoTracking().Where(e => e.FeedSourceId == source).ToListAsync(Ct)).OrderBy(e => e.ExternalId, StringComparer.Ordinal)];
    }

    private static async Task<FeedSource> SourceAsync(ItemHost host, Guid source)
    {
        await using var db = await host.ContextAsync();
        return await db.FeedSources.AsNoTracking().SingleAsync(s => s.Id == source, Ct);
    }

    private static async Task<JsonObject> ListAsync(ItemHost host, Guid library, Guid user) =>
        await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library}/feeds/entries", userId: user));

    private static List<(string Title, DateTimeOffset PublishedAt, bool Watched, int? Position)> Items(JsonObject page) =>
        [.. page["items"]!.AsArray().Select(e => ((string)e!["title"]!, e["publishedAt"]!.GetValue<DateTimeOffset>(), (bool)e["watched"]!, (int?)e["positionSeconds"]))];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_follow_by_input_fetches_the_feed_notifies_each_follower_once_and_serves_entries_states_and_play_targets(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var casts = await CastsAsync(host, "Casts");
        var more = await CastsAsync(host, "More casts");
        var listener = await UserAsync(host, casts, more);
        var neighbour = await UserAsync(host, casts);
        var revoked = await UserAsync(host, casts);
        var outsider = await UserAsync(host, more);
        await FeedAsync(host, 1, new { title = "Morning cast", complete = true, entries = new[] { new { entryId = "e1", title = "Episode 1", publishedAt = Start.AddDays(-2) } } });

        var created = await FollowedAsync(host, casts, listener, "feed:1");
        var sourceId = created["feedSourceId"]!.GetValue<Guid>();
        Job firstFetch;
        await using (var db = await host.ContextAsync())
            firstFetch = await db.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.FeedFetch, Ct);
        firstFetch = await host.WaitForJobAsync(firstFetch.Id);
        var again = await FollowedAsync(host, casts, listener, "feed:1", HttpStatusCode.OK);
        var elsewhere = await FollowedAsync(host, more, listener, "feed:1");
        var neighbourFollow = await FollowedAsync(host, casts, neighbour, "feed:1");
        await FollowedAsync(host, casts, revoked, "feed:1");
        using (var revoke = await host.SendAsync(HttpMethod.Put, $"/users/{revoked}/libraries", new { libraryIds = Array.Empty<Guid>() }))
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);

        Assert.Equal((Full, "Morning cast", "https://images.example.org/feeds/1.png", true, casts),
            ((string)created["addonId"]!, (string)created["title"]!, (string?)created["thumbnailUrl"], (bool)created["available"]!, created["libraryId"]!.GetValue<Guid>()));
        Assert.Equal(created.ToJsonString(), again.ToJsonString());
        Assert.Equal((sourceId, more), (elsewhere["feedSourceId"]!.GetValue<Guid>(), elsewhere["libraryId"]!.GetValue<Guid>()));
        Assert.Equal(sourceId, neighbourFollow["feedSourceId"]!.GetValue<Guid>());
        Assert.Equal((JobTargetTypes.FeedSource, (Guid?)sourceId), (firstFetch.TargetType, firstFetch.TargetId));
        Assert.Equal((1L, 1L, 0L, 1L, 0L), Counters(JsonNode.Parse(firstFetch.Result!)!.AsObject()));
        await using (var db = await host.ContextAsync())
            Assert.Equal(1, await db.Jobs.CountAsync(j => j.Kind == JobKinds.FeedFetch, Ct));

        // Episode 2 is written at UTC+2 one hour after the follows; Far ahead lies more than a day ahead and is clamped to the fetch.
        await EntryAsync(host, 1, "e2", "Episode 2", Start.AddHours(1).ToOffset(TimeSpan.FromHours(2)));
        await EntryAsync(host, 1, "e3", "Far ahead", Start.AddDays(1).AddMinutes(1));
        var second = await FetchAllAsync(host);

        var entries = await EntriesAsync(host, sourceId);
        Assert.Equal(
            [("feed-1.e1", "Episode 1", Start.AddDays(-2), (DateTimeOffset?)null), ("feed-1.e2", "Episode 2", Start.AddHours(1), null), ("feed-1.e3", "Far ahead", Start, null)],
            entries.Select(e => (e.ExternalId, e.Title, e.PublishedAt, e.UnavailableAt)));
        Assert.All(entries, e => Assert.Equal(TimeSpan.Zero, e.PublishedAt.Offset));
        var source = await SourceAsync(host, sourceId);
        Assert.Equal(("Morning cast", (DateTimeOffset?)Start, """{"fetch":2}""", 0), (source.Title, source.LastFetchedAt, source.FetchState, source.FailedRuns));
        var e2 = entries[1].Id;
        await using (var db = await host.ContextAsync())
        {
            var notes = await db.UserNotifications.AsNoTracking().Where(n => n.Kind == NotificationKinds.FeedEntry).ToListAsync(Ct);
            Assert.Equal(
                new[] { (listener, $"feed-entry:{e2}"), (neighbour, $"feed-entry:{e2}") }.OrderBy(n => n.Item1),
                notes.Select(n => (n.UserId, n.DedupeKey)).OrderBy(n => n.UserId));
            Assert.Equal((Guid?)casts, notes.Single(n => n.UserId == neighbour).TargetLibraryId);
            Assert.Contains(notes.Single(n => n.UserId == listener).TargetLibraryId!.Value, new[] { casts, more });
            Assert.Equal(e2, JsonNode.Parse(notes.Single(n => n.UserId == listener).PayloadJson)!["entryId"]!.GetValue<Guid>());
        }
        Assert.Equal((1L, 1L, 0L, 2L, 2L), Counters(second));

        var listed = await ListAsync(host, casts, listener);
        var watched = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{e2}/state", new { watched = true }, listener));
        var positioned = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{e2}/state", new { positionSeconds = 604_800 }, listener));
        var tooFar = await CodeAsync(host.SendAsync(HttpMethod.Put, $"/feeds/entries/{e2}/state", new { positionSeconds = 604_801 }, listener));
        var negative = await CodeAsync(host.SendAsync(HttpMethod.Put, $"/feeds/entries/{e2}/state", new { positionSeconds = -1 }, listener));
        var unwatched = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{e2}/state", new { watched = false }, listener));
        var afterStates = await ListAsync(host, casts, listener);

        Assert.Equal([("Episode 2", Start.AddHours(1), false, (int?)null), ("Far ahead", Start, false, null), ("Episode 1", Start.AddDays(-2), false, null)], Items(listed));
        Assert.Null((string?)listed["nextCursor"]);
        var first = listed["items"]![0]!;
        Assert.Equal((e2, sourceId, Full, "Morning cast", true),
            (first["id"]!.GetValue<Guid>(), first["feedSourceId"]!.GetValue<Guid>(), (string)first["addonId"]!, (string)first["sourceTitle"]!, (bool)first["available"]!));
        Assert.Equal((true, (int?)null), ((bool)watched["watched"]!, (int?)watched["positionSeconds"]));
        Assert.Equal((true, (int?)604_800), ((bool)positioned["watched"]!, (int?)positioned["positionSeconds"]));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), tooFar);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), negative);
        Assert.Equal((false, (int?)604_800), ((bool)unwatched["watched"]!, (int?)unwatched["positionSeconds"]));
        Assert.Equal(("Episode 2", false, (int?)604_800), (Items(afterStates)[0].Title, Items(afterStates)[0].Watched, Items(afterStates)[0].Position));
        await using (var db = await host.ContextAsync())
        {
            var state = await db.FeedEntryStates.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((listener, Full, "feed-1.e2", (DateTimeOffset?)null, (int?)604_800), (state.UserId, state.SourceKind, state.ExternalId, state.WatchedAt, state.PositionSeconds));
        }

        var play = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/feeds/entries/{e2}/play", userId: listener));
        await ModesAsync(host, new() { ["fullfeed.play"] = "badEngine" });
        var badEngine = await CodeAsync(host.SendAsync(HttpMethod.Get, $"/feeds/entries/{e2}/play", userId: listener));
        await ModesAsync(host, new() { ["fullfeed.play"] = "throw" });
        var thrown = await CodeAsync(host.SendAsync(HttpMethod.Get, $"/feeds/entries/{e2}/play", userId: listener));
        await ModesAsync(host, []);

        Assert.Equal((e2, "audio-player", "https://media.example.org/fullfeed/1/e2.mp3"),
            (play["entryId"]!.GetValue<Guid>(), (string)play["engine"]!, (string)play["parameters"]!["url"]!));
        Assert.Equal((HttpStatusCode.BadGateway, "feed.source_failed"), badEngine);
        Assert.Equal((HttpStatusCode.BadGateway, "feed.source_failed"), thrown);

        var neighbourFollowId = neighbourFollow["id"]!.GetValue<Guid>();
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Delete, $"/libraries/{casts}/feeds/{neighbourFollowId}", userId: listener)));
        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Get, $"/libraries/{casts}/feeds", userId: outsider)));
        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Get, $"/libraries/{casts}/feeds/entries", userId: outsider)));
        Assert.Equal((HttpStatusCode.NotFound, "library.not_found"), await CodeAsync(FollowAsync(host, casts, outsider, new { input = "feed:1" })));
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Get, $"/feeds/entries/{e2}/play", userId: outsider)));
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Put, $"/feeds/entries/{e2}/state", new { watched = true }, outsider)));
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Get, $"/feeds/entries/{e2}/play", userId: revoked)));
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/libraries/{casts}/feeds/{neighbourFollowId}", userId: neighbour)).StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"), await CodeAsync(host.SendAsync(HttpMethod.Get, $"/feeds/entries/{e2}/play", userId: neighbour)));
        await using (var db = await host.ContextAsync())
            Assert.Equal(3, await db.FeedFollows.CountAsync(f => f.FeedSourceId == sourceId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Later_fetches_mark_a_missing_entry_unavailable_bring_it_back_keep_entries_on_an_incremental_fetch_and_count_a_failed_run(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var casts = await CastsAsync(host, "Casts");
        var listener = await UserAsync(host, casts);
        await FeedAsync(host, 2, new
        {
            title = "Night cast", complete = true,
            entries = new[] { new { entryId = "a", title = "A", publishedAt = Start.AddDays(-3) }, new { entryId = "b", title = "B", publishedAt = Start.AddDays(-2) } },
        });
        var sourceId = (await FollowedAsync(host, casts, listener, "feed:2"))["feedSourceId"]!.GetValue<Guid>();
        await host.WaitForIdleAsync(JobKinds.FeedFetch);
        var b = (await EntriesAsync(host, sourceId)).Single(e => e.ExternalId == "feed-2.b").Id;

        using (var removed = await host.FullAsync(HttpMethod.Delete, "feeds/2/entries/b"))
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var missing = await FetchAllAsync(host);
        var whileMissing = await EntriesAsync(host, sourceId);
        var listedWhileMissing = await ListAsync(host, casts, listener);
        var playMissing = await CodeAsync(host.SendAsync(HttpMethod.Get, $"/feeds/entries/{b}/play", userId: listener));
        var stateMissing = await host.SendAsync(HttpMethod.Put, $"/feeds/entries/{b}/state", new { watched = true }, listener);

        await EntryAsync(host, 2, "b", "B", Start.AddDays(-2));
        var back = await FetchAllAsync(host);
        var afterBack = await EntriesAsync(host, sourceId);
        var listedAfterBack = await ListAsync(host, casts, listener);

        await FeedAsync(host, 2, new { complete = false, entries = new[] { new { entryId = "c", title = "C", publishedAt = Start.AddDays(-1) } } });
        var incremental = await FetchAllAsync(host);
        var afterIncremental = await EntriesAsync(host, sourceId);
        var beforeFailure = await SourceAsync(host, sourceId);

        await ModesAsync(host, new() { ["fullfeed.fetch"] = "throw" });
        var failed = await FetchAllAsync(host);
        var afterFailure = await SourceAsync(host, sourceId);
        var entriesAfterFailure = await EntriesAsync(host, sourceId);
        await ModesAsync(host, []);
        var recovered = await FetchAllAsync(host);
        var afterRecovery = await SourceAsync(host, sourceId);

        Assert.Equal((1L, 1L, 0L, 0L, 0L), Counters(missing));
        Assert.Equal([("feed-2.a", (DateTimeOffset?)null), ("feed-2.b", Start)], whileMissing.Select(e => (e.ExternalId, e.UnavailableAt)));
        Assert.Equal(["A"], Items(listedWhileMissing).Select(i => i.Title));
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"), playMissing);
        Assert.Equal(HttpStatusCode.OK, stateMissing.StatusCode);
        Assert.Equal((1L, 1L, 0L, 0L, 0L), Counters(back));
        Assert.Equal([("feed-2.a", (DateTimeOffset?)null), ("feed-2.b", null)], afterBack.Select(e => (e.ExternalId, e.UnavailableAt)));
        Assert.Equal([("B", true), ("A", false)], Items(listedAfterBack).Select(i => (i.Title, i.Watched)));
        Assert.Equal((1L, 1L, 0L, 1L, 0L), Counters(incremental));
        Assert.Equal([("feed-2.a", (DateTimeOffset?)null), ("feed-2.b", null), ("feed-2.c", null)], afterIncremental.Select(e => (e.ExternalId, e.UnavailableAt)));
        Assert.Equal((1L, 0L, 1L, 0L, 0L), Counters(failed));
        Assert.Equal((1, beforeFailure.LastFetchedAt, beforeFailure.FetchState), (afterFailure.FailedRuns, afterFailure.LastFetchedAt, afterFailure.FetchState));
        Assert.Equal(afterIncremental.Select(e => (e.Id, e.UnavailableAt)), entriesAfterFailure.Select(e => (e.Id, e.UnavailableAt)));
        Assert.Equal((1L, 1L, 0L, 0L, 0L), Counters(recovered));
        Assert.Equal((0, """{"fetch":5}"""), (afterRecovery.FailedRuns, afterRecovery.FetchState));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_follow_answer_of_the_source_maps_to_its_code_and_stores_nothing(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var casts = await CastsAsync(host, "Casts");
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var user = await UserAsync(host, casts, movies.Id);

        var tooLong = await CodeAsync(FollowAsync(host, casts, user, new { input = "feed:1" + new string('0', 2043) }));
        var unknown = await CodeAsync(FollowAsync(host, casts, user, new { input = "podcast:1" }));
        var notServed = await CodeAsync(FollowAsync(host, movies.Id, user, new { input = "feed:1" }));
        var otherSource = await CodeAsync(FollowAsync(host, casts, user, new { input = "feed:1", source = AddonFixture.Library.Id }));
        await ModesAsync(host, new() { ["fullfeed.resolve"] = "invalid" });
        var invalid = await ProblemAsync(FollowAsync(host, casts, user, new { input = "feed:1" }));
        await ModesAsync(host, new() { ["fullfeed.resolve"] = "badKey" });
        var badCode = await CodeAsync(FollowAsync(host, casts, user, new { input = "feed:1" }));
        await ModesAsync(host, new() { ["fullfeed.resolve"] = "throw" });
        var thrown = await CodeAsync(FollowAsync(host, casts, user, new { input = "feed:1" }));
        await ModesAsync(host, []);
        var longest = await host.ReadAsync<JsonObject>(await FollowAsync(host, casts, user, new { input = "feed:" + new string('x', 2043) }), HttpStatusCode.NotFound);

        Assert.Equal((HttpStatusCode.BadRequest, "feed.input_invalid"), tooLong);
        Assert.Equal((HttpStatusCode.NotFound, "feed.not_found"), unknown);
        Assert.Equal((HttpStatusCode.Conflict, "feature.unavailable"), notServed);
        Assert.Equal((HttpStatusCode.Conflict, "feature.unavailable"), otherSource);
        Assert.Equal((HttpStatusCode.BadRequest, "feed.input_invalid", $"{Full}.bad-input", "The feed source cannot use this input. Check the address and try again."), invalid);
        Assert.Equal((HttpStatusCode.BadGateway, "feed.source_failed"), badCode);
        Assert.Equal((HttpStatusCode.BadGateway, "feed.source_failed"), thrown);
        Assert.Equal("feed.not_found", (string)longest["code"]!);
        await using var db = await host.ContextAsync();
        Assert.Equal((0, 0, 0), (await db.FeedSources.CountAsync(Ct), await db.FeedFollows.CountAsync(Ct), await db.Jobs.CountAsync(j => j.Kind == JobKinds.FeedFetch, Ct)));
    }
}
