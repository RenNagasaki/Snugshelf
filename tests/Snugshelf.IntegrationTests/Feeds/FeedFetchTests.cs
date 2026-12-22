using System.Data.Common;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notifications;
using Snugshelf.Integrations.Feeds.Fetch;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Feeds;

/// <summary>
/// Job <c>feed-fetch</c>, the <c>feed-entry</c> notifications, the timer and the housekeeping step <c>feed-retention</c>
/// (decisions 8, 15 and 22 of plan <c>m8-ext-import-feeds</c>). The fetch runs against <c>fullfeed</c> of the Full fixture
/// (entries written through its <c>PUT feeds/{feed}</c>), the job called directly with the background timer removed; the
/// timer and retention run on an <see cref="ItemHost"/> with a fake clock. Both providers.
/// </summary>
public sealed partial class FeedFetchTests(PostgresFixture postgres)
{
    private const string Full = ServiceFixtureHost.FullId;
    private const string Casts = "casts";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void WithoutTicker(IServiceCollection services)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(FeedFetchTicker)).ToList())
            services.Remove(descriptor);
    }

    private static Task<ServiceFixtureHost> StartAsync(DatabaseKind kind, PostgresFixture postgres) =>
        ServiceFixtureHost.StartAsync(kind, postgres, WithoutTicker);

    private static async Task<Guid> LibraryAsync(Func<Task<SnugshelfDbContext>> contexts, string name, DateTimeOffset at)
    {
        var library = new Library { Name = name, Type = Casts, CreatedAt = at };
        await using var db = await contexts();
        db.Libraries.Add(library);
        await db.SaveChangesAsync(Ct);
        return library.Id;
    }

    private static async Task<Guid> UserAsync(ServiceFixtureHost f, string name, params Guid[] libraries)
    {
        var user = await f.UserAsync(name);
        await using var db = await f.ContextAsync();
        foreach (var library in libraries)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user, LibraryId = library });
        await db.SaveChangesAsync(Ct);
        return user;
    }

    private static async Task<Guid> SourceAsync(Func<Task<SnugshelfDbContext>> contexts, string externalId, DateTimeOffset? lastFetchedAt = null,
        string? fetchState = null, string addonId = Full, Guid? id = null)
    {
        var source = new FeedSource { AddonId = addonId, ExternalId = externalId, Title = "Stored " + externalId, LastFetchedAt = lastFetchedAt, FetchState = fetchState };
        if (id is { } given)
            source.Id = given;
        await using var db = await contexts();
        db.FeedSources.Add(source);
        await db.SaveChangesAsync(Ct);
        return source.Id;
    }

    private static async Task FollowAsync(Func<Task<SnugshelfDbContext>> contexts, Guid user, Guid library, Guid source, DateTimeOffset createdAt)
    {
        await using var db = await contexts();
        db.FeedFollows.Add(new FeedFollow { UserId = user, LibraryId = library, FeedSourceId = source, CreatedAt = createdAt });
        await db.SaveChangesAsync(Ct);
    }

    private static async Task FeedAsync(ServiceFixtureHost f, int feed, string? title, bool complete, params (string Id, string Title, DateTimeOffset At)[] entries)
    {
        var response = await f.FullAsync(HttpMethod.Put, $"feeds/{feed}", new
        {
            title, complete, entries = entries.Select(e => new { entryId = e.Id, title = e.Title, publishedAt = e.At }).ToArray(),
        });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static Task<IReadOnlyDictionary<string, long>> RunAsync(ServiceFixtureHost f, Guid? target = null) =>
        f.Services.GetRequiredService<FeedFetchJob>().RunAsync(target, null, Ct);

    private static async Task<List<FeedEntry>> EntriesAsync(Func<Task<SnugshelfDbContext>> contexts, Guid source)
    {
        await using var db = await contexts();
        return [.. (await db.FeedEntries.AsNoTracking().Where(e => e.FeedSourceId == source).ToListAsync(Ct)).OrderBy(e => e.ExternalId, StringComparer.Ordinal)];
    }

    private static async Task<FeedSource> SourceRowAsync(Func<Task<SnugshelfDbContext>> contexts, Guid source)
    {
        await using var db = await contexts();
        return await db.FeedSources.AsNoTracking().SingleAsync(s => s.Id == source, Ct);
    }

    private static async Task<List<UserNotification>> NotificationsAsync(Func<Task<SnugshelfDbContext>> contexts)
    {
        await using var db = await contexts();
        return await db.UserNotifications.AsNoTracking().Where(n => n.Kind == NotificationKinds.FeedEntry).ToListAsync(Ct);
    }

    private static async Task<Dictionary<Guid, string>> EntryIdsAsync(Func<Task<SnugshelfDbContext>> contexts)
    {
        await using var db = await contexts();
        return await db.FeedEntries.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.ExternalId, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_fetch_stores_exact_titles_and_utc_dates_clamps_a_far_future_date_and_writes_the_source(DatabaseKind kind)
    {
        await using var f = await StartAsync(kind, postgres);
        var now = f.Clock.GetUtcNow();
        var library = await LibraryAsync(f.ContextAsync, "Casts", now);
        var user = await UserAsync(f, "listener", library);
        var source = await SourceAsync(f.ContextAsync, "feed-1");
        await FollowAsync(f.ContextAsync, user, library, source, now.AddDays(-30));
        var local = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.FromHours(2));
        await FeedAsync(f, 1, "Morning cast", true,
            ("local", "Local time", local), ("ahead", "A day ahead", now.AddDays(1)), ("far", "Far ahead", now.AddDays(1).AddMinutes(1)));

        var counters = await RunAsync(f);

        var entries = await EntriesAsync(f.ContextAsync, source);
        Assert.Equal(
            [
                ("feed-1.ahead", "A day ahead", now.AddDays(1), now, (DateTimeOffset?)null),
                ("feed-1.far", "Far ahead", now, now, null),
                ("feed-1.local", "Local time", new DateTimeOffset(2026, 12, 20, 7, 30, 0, TimeSpan.Zero), now, null),
            ],
            entries.Select(e => (e.ExternalId, e.Title, e.PublishedAt, e.FetchedAt, e.UnavailableAt)));
        Assert.All(entries, e => Assert.Equal(TimeSpan.Zero, e.PublishedAt.Offset));
        var row = await SourceRowAsync(f.ContextAsync, source);
        Assert.Equal(("Morning cast", (DateTimeOffset?)now, """{"fetch":1}""", 0), (row.Title, row.LastFetchedAt, row.FetchState, row.FailedRuns));
        Assert.Equal((1L, 1L, 0L, 3L), (counters["sources"], counters["fetched"], counters["failed"], counters["new-entries"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Existing_entries_stay_a_complete_fetch_marks_missing_ones_and_an_incremental_fetch_marks_nothing(DatabaseKind kind)
    {
        await using var f = await StartAsync(kind, postgres);
        var start = f.Clock.GetUtcNow();
        var library = await LibraryAsync(f.ContextAsync, "Casts", start);
        var user = await UserAsync(f, "listener", library);
        var source = await SourceAsync(f.ContextAsync, "feed-2");
        await FollowAsync(f.ContextAsync, user, library, source, start.AddDays(-30));
        var at = start.AddDays(-20);

        await FeedAsync(f, 2, null, true, ("a", "A", at), ("b", "B", at));
        await RunAsync(f);
        var first = await EntriesAsync(f.ContextAsync, source);

        f.Clock.Advance(TimeSpan.FromHours(1));
        var missingAt = f.Clock.GetUtcNow();
        await FeedAsync(f, 2, null, true, ("b", "B renamed", at.AddDays(1)));
        var second = await RunAsync(f);
        var afterMissing = await EntriesAsync(f.ContextAsync, source);

        f.Clock.Advance(TimeSpan.FromHours(1));
        await FeedAsync(f, 2, null, true, ("a", "A", at), ("b", "B", at));
        await RunAsync(f);
        var afterBack = await EntriesAsync(f.ContextAsync, source);

        f.Clock.Advance(TimeSpan.FromHours(1));
        var incrementalAt = f.Clock.GetUtcNow();
        await FeedAsync(f, 2, null, false, ("c", "C", at.AddDays(2)));
        var incremental = await RunAsync(f);
        var afterIncremental = await EntriesAsync(f.ContextAsync, source);

        Assert.Equal(0L, second["new-entries"]);
        Assert.Equal(
            [(first[0].Id, "feed-2.a", "A", at, (DateTimeOffset?)missingAt), (first[1].Id, "feed-2.b", "B", at, null)],
            afterMissing.Select(e => (e.Id, e.ExternalId, e.Title, e.PublishedAt, e.UnavailableAt)));
        Assert.Equal([(DateTimeOffset?)null, null], afterBack.Select(e => e.UnavailableAt));
        Assert.Equal(1L, incremental["new-entries"]);
        Assert.Equal(
            [("feed-2.a", (DateTimeOffset?)null), ("feed-2.b", null), ("feed-2.c", null)],
            afterIncremental.Select(e => (e.ExternalId, e.UnavailableAt)));
        Assert.Equal((DateTimeOffset?)incrementalAt, (await SourceRowAsync(f.ContextAsync, source)).LastFetchedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_fetch_counts_a_run_and_keeps_everything_and_a_success_resets_the_count(DatabaseKind kind)
    {
        await using var f = await StartAsync(kind, postgres);
        var start = f.Clock.GetUtcNow();
        var library = await LibraryAsync(f.ContextAsync, "Casts", start);
        var user = await UserAsync(f, "listener", library);
        var source = await SourceAsync(f.ContextAsync, "feed-3");
        await FollowAsync(f.ContextAsync, user, library, source, start.AddDays(-30));
        await FeedAsync(f, 3, "Cast", true, ("a", "A", start.AddDays(-20)));
        await RunAsync(f);

        f.Clock.Advance(TimeSpan.FromHours(1));
        await FeedAsync(f, 3, "Renamed", true, ("b", "B", start.AddDays(-19)));
        await f.StateAsync(new { modes = new Dictionary<string, string> { ["fullfeed.fetch"] = "throw" } });
        var thrown = await RunAsync(f);
        await f.StateAsync(new { modes = new Dictionary<string, string> { ["fullfeed.fetch"] = "badKey" } });
        await RunAsync(f);
        var failed = await SourceRowAsync(f.ContextAsync, source);
        var entriesAfterFailure = await EntriesAsync(f.ContextAsync, source);

        await f.StateAsync(new { modes = new Dictionary<string, string>() });
        var succeeded = await RunAsync(f);
        var recovered = await SourceRowAsync(f.ContextAsync, source);

        Assert.Equal((1L, 0L), (thrown["failed"], thrown["fetched"]));
        Assert.Equal((2, "Cast", (DateTimeOffset?)start, """{"fetch":1}"""), (failed.FailedRuns, failed.Title, failed.LastFetchedAt, failed.FetchState));
        Assert.Equal([("feed-3.a", (DateTimeOffset?)null)], entriesAfterFailure.Select(e => (e.ExternalId, e.UnavailableAt)));
        Assert.Equal((0L, 1L), (succeeded["failed"], succeeded["fetched"]));
        Assert.Equal((0, "Renamed", (DateTimeOffset?)start.AddHours(1), """{"fetch":2}"""),
            (recovered.FailedRuns, recovered.Title, recovered.LastFetchedAt, recovered.FetchState));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Only_followed_sources_of_available_addons_are_fetched_oldest_first_and_a_target_alone(DatabaseKind kind)
    {
        await using var f = await StartAsync(kind, postgres);
        var now = f.Clock.GetUtcNow();
        var library = await LibraryAsync(f.ContextAsync, "Casts", now);
        var user = await UserAsync(f, "listener", library);
        var recent = await SourceAsync(f.ContextAsync, "feed-4", now.AddHours(-1), """{"fetch":7}""");
        var never = await SourceAsync(f.ContextAsync, "feed-5");
        var old = await SourceAsync(f.ContextAsync, "feed-6", now.AddDays(-3));
        var unfollowed = await SourceAsync(f.ContextAsync, "feed-7");
        var foreign = await SourceAsync(f.ContextAsync, "feed-8", addonId: "org.example.gone");
        foreach (var followed in new[] { recent, never, old, foreign })
            await FollowAsync(f.ContextAsync, user, library, followed, now.AddDays(-30));

        var all = await RunAsync(f);
        var last = await f.StoreAsync("last:fullfeed-fetch");
        var afterAll = await SourceRowAsync(f.ContextAsync, unfollowed);
        var foreignRow = await SourceRowAsync(f.ContextAsync, foreign);

        f.Clock.Advance(TimeSpan.FromHours(1));
        var targeted = await RunAsync(f, old);

        Assert.Equal((3L, 3L), (all["sources"], all["fetched"]));
        Assert.Equal(("feed-4", """{"fetch":7}"""), (last!["ExternalId"]!.GetValue<string>(), last["FetchState"]!.GetValue<string>()));
        Assert.Equal(((DateTimeOffset?)null, (DateTimeOffset?)null), (afterAll.LastFetchedAt, foreignRow.LastFetchedAt));
        Assert.Equal((1L, 1L), (targeted["sources"], targeted["fetched"]));
        var fetched = new List<(string, DateTimeOffset?)>();
        foreach (var id in new[] { recent, never, old })
        {
            var row = await SourceRowAsync(f.ContextAsync, id);
            fetched.Add((row.ExternalId, row.LastFetchedAt));
        }
        Assert.Equal([("feed-4", (DateTimeOffset?)now), ("feed-5", now), ("feed-6", now.AddHours(1))], fetched);

        Assert.Equal(HttpStatusCode.OK, (await f.SendAsync(HttpMethod.Put, $"/addons/{Full}/enabled", new { enabled = false })).StatusCode);
        var disabled = await RunAsync(f);
        Assert.Equal((0L, 0L), (disabled["sources"], disabled["fetched"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_entry_notifies_each_follower_once_within_the_window_and_the_library_access(DatabaseKind kind)
    {
        await using var f = await StartAsync(kind, postgres);
        var now = f.Clock.GetUtcNow();
        var first = await LibraryAsync(f.ContextAsync, "Casts A", now);
        var second = await LibraryAsync(f.ContextAsync, "Casts B", now);
        var longAgo = await UserAsync(f, "long-ago", first);
        var recent = await UserAsync(f, "recent", first);
        var outsider = await UserAsync(f, "outsider");
        var twice = await UserAsync(f, "twice", first, second);
        var disabled = await UserAsync(f, "disabled", first);
        await using (var db = await f.ContextAsync())
        {
            await db.Users.Where(u => u.Id == disabled).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct);
        }
        var source = await SourceAsync(f.ContextAsync, "feed-9");
        var followedAt = now.AddHours(-1);
        await FollowAsync(f.ContextAsync, longAgo, first, source, now.AddDays(-30));
        await FollowAsync(f.ContextAsync, recent, first, source, followedAt);
        await FollowAsync(f.ContextAsync, outsider, first, source, now.AddDays(-30));
        await FollowAsync(f.ContextAsync, twice, second, source, now.AddDays(-30));
        await FollowAsync(f.ContextAsync, twice, first, source, now.AddDays(-20));
        await FollowAsync(f.ContextAsync, disabled, first, source, now.AddDays(-30));
        var window = TimeSpan.FromDays(7);
        await FeedAsync(f, 9, null, true,
            ("at-follow", "At the follow", followedAt), ("after-follow", "After the follow", followedAt.AddMinutes(1)),
            ("inside", "Inside the window", now - window + TimeSpan.FromMinutes(1)), ("outside", "Outside the window", now - window - TimeSpan.FromMinutes(1)));

        var counters = await RunAsync(f);
        f.Clock.Advance(TimeSpan.FromHours(1));
        var again = await RunAsync(f);

        var ids = await EntryIdsAsync(f.ContextAsync);
        var rows = await NotificationsAsync(f.ContextAsync);
        var users = new Dictionary<Guid, string> { [longAgo] = "long-ago", [recent] = "recent", [twice] = "twice" };
        Assert.Equal(
            [
                ("long-ago", "feed-9.after-follow", first), ("long-ago", "feed-9.at-follow", first), ("long-ago", "feed-9.inside", first),
                ("recent", "feed-9.after-follow", first),
                ("twice", "feed-9.after-follow", second), ("twice", "feed-9.at-follow", second), ("twice", "feed-9.inside", second),
            ],
            rows.Select(r => (users.GetValueOrDefault(r.UserId, "other"), ids[Guid.Parse(r.DedupeKey["feed-entry:".Length..])], r.TargetLibraryId!.Value))
                .OrderBy(r => r.Item1, StringComparer.Ordinal).ThenBy(r => r.Item2, StringComparer.Ordinal));
        var one = rows.First(r => r.UserId == recent);
        var entryId = Guid.Parse(one.DedupeKey["feed-entry:".Length..]);
        Assert.Equal(("feed-entry:" + entryId.ToString("D"), $$"""{"entryId":"{{entryId:D}}"}"""), (one.DedupeKey, one.PayloadJson));
        Assert.Equal((7L, 0L), (counters["notifications"], again["notifications"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_box_shows_the_entry_with_its_source_and_hides_it_once_unavailable(DatabaseKind kind)
    {
        await using var f = await StartAsync(kind, postgres);
        var now = f.Clock.GetUtcNow();
        var library = await LibraryAsync(f.ContextAsync, "Casts", now);
        var user = await UserAsync(f, "listener", library);
        var source = await SourceAsync(f.ContextAsync, "feed-10");
        await FollowAsync(f.ContextAsync, user, library, source, now.AddDays(-30));
        await FeedAsync(f, 10, "Morning cast", true, ("ep-1", "Episode 1", now.AddHours(-2)));
        await RunAsync(f);
        var entry = Assert.Single(await EntriesAsync(f.ContextAsync, source));

        var page = await f.Host.ReadAsync<NotificationPage>(await f.SendAsync(HttpMethod.Get, "/notifications", userId: user));
        await FeedAsync(f, 10, null, true);
        await RunAsync(f);
        var hidden = await f.Host.ReadAsync<NotificationPage>(await f.SendAsync(HttpMethod.Get, "/notifications", userId: user));

        var item = Assert.Single(page.Items);
        Assert.Equal((NotificationKinds.FeedEntry, "Episode 1", "New in Morning cast: Episode 1", (Guid?)library),
            (item.Kind, item.Title, item.Text, item.Target.LibraryId));
        Assert.Equal(
            new Dictionary<string, string> { [FeedEntryDetails.EntryId] = entry.Id.ToString("D"), [FeedEntryDetails.SourceTitle] = "Morning cast" },
            item.Details);
        Assert.Empty(hidden.Items);
    }

    private static readonly DateTimeOffset Night = new(2026, 12, 22, 3, 0, 0, TimeSpan.Zero);

    private static async Task<int> RetentionAsync(ItemHost host, DateTimeOffset now)
    {
        var step = host.Host.Services.GetServices<IHousekeepingStep>().Single(s => s.Name == "feed-retention");
        var deleted = 0;
        while (true)
        {
            await using var db = await host.ContextAsync();
            var result = await step.RunAsync(db, new HousekeepingContext(now), Ct);
            deleted += result.Deleted;
            if (!result.More)
                return deleted;
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Retention_removes_unfollowed_sources_older_than_thirty_days_fetched_or_never_fetched(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var age = TimeSpan.FromDays(30);
        var minute = TimeSpan.FromMinutes(1);
        var library = await LibraryAsync(host.ContextAsync, "Casts", Night);
        var user = await host.AddUserAsync();
        var fetchedKept = await SourceAsync(host.ContextAsync, "fetched-kept", Night - age + minute);
        var fetchedGone = await SourceAsync(host.ContextAsync, "fetched-gone", Night - age - minute);
        var neverKept = await SourceAsync(host.ContextAsync, "never-kept", id: Guid.CreateVersion7(Night - age + minute));
        var neverGone = await SourceAsync(host.ContextAsync, "never-gone", id: Guid.CreateVersion7(Night - age - minute));
        var followedOld = await SourceAsync(host.ContextAsync, "followed-old", Night.AddYears(-1));
        var followedNever = await SourceAsync(host.ContextAsync, "followed-never", id: Guid.CreateVersion7(Night.AddYears(-1)));
        await FollowAsync(host.ContextAsync, user, library, followedOld, Night.AddYears(-1));
        await FollowAsync(host.ContextAsync, user, library, followedNever, Night.AddYears(-1));
        await using (var db = await host.ContextAsync())
        {
            db.FeedEntries.Add(new FeedEntry { FeedSourceId = fetchedGone, ExternalId = "x", Title = "X", PublishedAt = Night, FetchedAt = Night });
            db.FeedEntryStates.Add(new FeedEntryState { UserId = user, SourceKind = Full, ExternalId = "x", WatchedAt = Night, UpdatedAt = Night.AddYears(-1) });
            await db.SaveChangesAsync(Ct);
        }

        var deleted = await RetentionAsync(host, Night);

        await using var check = await host.ContextAsync();
        var left = await check.FeedSources.AsNoTracking().Select(s => s.Id).ToListAsync(Ct);
        Assert.Equal(new HashSet<Guid> { fetchedKept, neverKept, followedOld, followedNever }, left.ToHashSet());
        Assert.False(left.Contains(fetchedGone) || left.Contains(neverGone));
        Assert.Equal(0, await check.FeedEntries.CountAsync(Ct));
        Assert.Equal(1, await check.FeedEntryStates.CountAsync(Ct));
        Assert.Equal(2, deleted);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Retention_removes_entries_unavailable_for_thirty_days_keeps_the_1000_newest_and_drops_notifications_of_gone_entries(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await LibraryAsync(host.ContextAsync, "Casts", Night);
        var user = await host.AddUserAsync();
        var small = await SourceAsync(host.ContextAsync, "small", Night);
        var big = await SourceAsync(host.ContextAsync, "big", Night);
        await FollowAsync(host.ContextAsync, user, library, small, Night.AddYears(-1));
        await FollowAsync(host.ContextAsync, user, library, big, Night.AddYears(-1));
        var cutoff = Night - TimeSpan.FromDays(30);
        var stillThere = new FeedEntry { FeedSourceId = small, ExternalId = "kept", Title = "Kept", PublishedAt = Night, FetchedAt = Night, UnavailableAt = cutoff.AddMinutes(1) };
        var longGone = new FeedEntry { FeedSourceId = small, ExternalId = "gone", Title = "Gone", PublishedAt = Night, FetchedAt = Night, UnavailableAt = cutoff.AddMinutes(-1) };
        var bigEntries = Enumerable.Range(0, 1001)
            .Select(i => new FeedEntry
            {
                Id = new Guid($"00000000-0000-7000-8000-{i:D12}"), FeedSourceId = big, ExternalId = $"e{i:D4}", Title = "E",
                PublishedAt = Night.AddMinutes(-((i + 1) / 2)), FetchedAt = Night,
            })
            .ToList();
        await using (var db = await host.ContextAsync())
        {
            db.FeedEntries.AddRange([stillThere, longGone, .. bigEntries]);
            db.UserNotifications.AddRange(
                new UserNotification { UserId = user, Kind = NotificationKinds.FeedEntry, DedupeKey = FeedFetchJob.DedupeKey(stillThere.Id), PayloadJson = "{}", CreatedAt = Night },
                new UserNotification { UserId = user, Kind = NotificationKinds.FeedEntry, DedupeKey = FeedFetchJob.DedupeKey(longGone.Id), PayloadJson = "{}", CreatedAt = Night },
                new UserNotification { UserId = user, Kind = NotificationKinds.FeedEntry, DedupeKey = FeedFetchJob.DedupeKey(bigEntries[999].Id), PayloadJson = "{}", CreatedAt = Night },
                new UserNotification { UserId = user, Kind = NotificationKinds.FeedEntry, DedupeKey = FeedFetchJob.DedupeKey(bigEntries[1000].Id), PayloadJson = "{}", CreatedAt = Night });
            await db.SaveChangesAsync(Ct);
        }

        var deleted = await RetentionAsync(host, Night);

        await using var check = await host.ContextAsync();
        Assert.Equal(["kept"], await check.FeedEntries.Where(e => e.FeedSourceId == small).Select(e => e.ExternalId).ToListAsync(Ct));
        var bigLeft = (await check.FeedEntries.Where(e => e.FeedSourceId == big).Select(e => e.ExternalId).ToListAsync(Ct)).ToHashSet();
        Assert.Equal(1000, bigLeft.Count);
        // e0999 and e1000 share the oldest minute; the higher id e1000 sorts newer, so e0999 goes.
        Assert.Equal((false, true), (bigLeft.Contains("e0999"), bigLeft.Contains("e1000")));
        var keys = await check.UserNotifications.Select(n => n.DedupeKey).ToListAsync(Ct);
        Assert.Equal(new[] { FeedFetchJob.DedupeKey(stillThere.Id), FeedFetchJob.DedupeKey(bigEntries[1000].Id) }.Order(StringComparer.Ordinal),
            keys.Order(StringComparer.Ordinal));
        Assert.Equal(4, deleted);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_follow_committed_right_before_the_retention_delete_keeps_its_source_and_entries(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var old = Night - TimeSpan.FromDays(31);
        var library = await LibraryAsync(host.ContextAsync, "Casts", Night);
        var user = await host.AddUserAsync();
        var raced = await SourceAsync(host.ContextAsync, "raced", old);
        var control = await SourceAsync(host.ContextAsync, "control", old);
        await using (var db = await host.ContextAsync())
        {
            db.FeedEntries.AddRange(
                new FeedEntry { FeedSourceId = raced, ExternalId = "raced.a", Title = "A", PublishedAt = old, FetchedAt = old },
                new FeedEntry { FeedSourceId = control, ExternalId = "control.a", Title = "A", PublishedAt = old, FetchedAt = old });
            await db.SaveChangesAsync(Ct);
        }
        var hook = new OnceBeforeSourceDelete(() => FollowAsync(host.ContextAsync, user, library, raced, Night));
        var services = host.Host.Services;
        var contexts = new SnugshelfDbContextFactory(services.GetRequiredService<IDatabaseProvider>(), services.GetRequiredService<ILoggerFactory>(),
            b => b.AddInterceptors(new ForbiddenSqlGuard(), hook), services.GetRequiredService<TimeProvider>());
        var step = services.GetServices<IHousekeepingStep>().Single(s => s.Name == "feed-retention");

        HousekeepingStepResult result;
        await using (var db = contexts.CreateDbContext())
        {
            // Postgres runs in a transaction like HousekeepingJobHandler; SQLite's BEGIN IMMEDIATE would block the follow's connection.
            await using var transaction = kind == DatabaseKind.Postgres ? await db.Database.BeginTransactionAsync(Ct) : null;
            result = await step.RunAsync(db, new HousekeepingContext(Night), Ct);
            if (transaction is not null)
                await transaction.CommitAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        Assert.Equal(1, hook.Fired);
        Assert.Equal([raced], await check.FeedSources.AsNoTracking().Select(s => s.Id).ToListAsync(Ct));
        Assert.Equal(["raced.a"], await check.FeedEntries.AsNoTracking().Select(e => e.ExternalId).ToListAsync(Ct));
        Assert.Equal([(user, library, raced)],
            (await check.FeedFollows.AsNoTracking().ToListAsync(Ct)).Select(f => (f.UserId, f.LibraryId, f.FeedSourceId)));
        Assert.Equal(new HousekeepingStepResult(1, false), result);
    }

    private static SnugshelfDbContextFactory RetentionContexts(ItemHost host, params IInterceptor[] extra)
    {
        var services = host.Host.Services;
        return new SnugshelfDbContextFactory(services.GetRequiredService<IDatabaseProvider>(), services.GetRequiredService<ILoggerFactory>(),
            b => b.AddInterceptors([new ForbiddenSqlGuard(), .. extra]), services.GetRequiredService<TimeProvider>());
    }

    /// <summary>
    /// Waits until another session's <c>DELETE FROM "FeedSource"</c> waits for a lock. Polls on an own autocommit connection:
    /// inside a transaction <c>pg_stat_activity</c> is a snapshot taken once.
    /// </summary>
    private static async Task WaitForBlockedSourceDeleteAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var poll = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND pid <> pg_backend_pid() AND wait_event_type = 'Lock' AND query LIKE 'DELETE FROM "FeedSource"%'
            """, connection);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while ((long)(await poll.ExecuteScalarAsync(cancellationToken))! == 0)
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The retention's source DELETE never waited for a lock.");
            await Task.Delay(20, cancellationToken);
        }
    }

    /// <summary>Sources last fetched 31 days before <see cref="Night"/> without follows, each with the entry <c>&lt;name&gt;.a</c>.</summary>
    private static async Task<Guid[]> OldSourcesAsync(ItemHost host, params string[] names)
    {
        var old = Night - TimeSpan.FromDays(31);
        var ids = new Guid[names.Length];
        for (var i = 0; i < names.Length; i++)
            ids[i] = await SourceAsync(host.ContextAsync, names[i], old);
        await using var db = await host.ContextAsync();
        db.FeedEntries.AddRange(names.Select((name, i) =>
            new FeedEntry { FeedSourceId = ids[i], ExternalId = name + ".a", Title = "A", PublishedAt = old, FetchedAt = old }));
        await db.SaveChangesAsync(Ct);
        return ids;
    }

    /// <summary>
    /// Inserts <paramref name="follow"/> uncommitted, starts the step on <paramref name="retention"/> (its transaction is the
    /// caller's), commits the follow once the source <c>DELETE</c> waits on it and returns the running step.
    /// </summary>
    private static async Task<Task<HousekeepingStepResult>> RunWhileAFollowCommitsAsync(ItemHost host, SnugshelfDbContext retention, FeedFollow follow)
    {
        var step = host.Host.Services.GetServices<IHousekeepingStep>().Single(s => s.Name == "feed-retention");
        await using var follower = RetentionContexts(host).CreateDbContext();
        await using var transaction = await follower.Database.BeginTransactionAsync(Ct);
        follower.FeedFollows.Add(follow);
        await follower.SaveChangesAsync(Ct);
        var run = Task.Run(() => step.RunAsync(retention, new HousekeepingContext(Night), Ct), Ct);
        try
        {
            await WaitForBlockedSourceDeleteAsync(host.Db.ConnectionString!, Ct);
            await transaction.CommitAsync(Ct);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await ((Task)run).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            throw;
        }
        return run;
    }

    [Fact]
    public async Task A_follow_committed_while_the_retention_delete_waits_on_it_keeps_its_source_and_entries()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Postgres, postgres);
        var library = await LibraryAsync(host.ContextAsync, "Casts", Night);
        var user = await host.AddUserAsync();
        var raced = (await OldSourcesAsync(host, "raced", "control"))[0];

        HousekeepingStepResult result;
        await using (var retention = RetentionContexts(host).CreateDbContext())
        {
            await using var housekeeping = await retention.Database.BeginTransactionAsync(Ct);
            result = await await RunWhileAFollowCommitsAsync(host, retention,
                new FeedFollow { UserId = user, LibraryId = library, FeedSourceId = raced, CreatedAt = Night });
            await housekeeping.CommitAsync(Ct);
        }

        Assert.Equal(new HousekeepingStepResult(1, false), result);
        await using var check = await host.ContextAsync();
        Assert.Equal([raced], await check.FeedSources.AsNoTracking().Select(s => s.Id).ToListAsync(Ct));
        Assert.Equal(["raced.a"], await check.FeedEntries.AsNoTracking().Select(e => e.ExternalId).ToListAsync(Ct));
        Assert.Equal([(user, library, raced)],
            (await check.FeedFollows.AsNoTracking().ToListAsync(Ct)).Select(f => (f.UserId, f.LibraryId, f.FeedSourceId)));
    }

    [Fact]
    public async Task A_second_follow_committed_while_the_retried_delete_waits_on_it_skips_the_step_and_rolls_everything_back()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Postgres, postgres);
        var library = await LibraryAsync(host.ContextAsync, "Casts", Night);
        var user = await host.AddUserAsync();
        var sources = await OldSourcesAsync(host, "raced1", "raced2", "control");
        var (raced1, raced2) = (sources[0], sources[1]);
        await using var second = RetentionContexts(host).CreateDbContext();
        var retry = new FollowOnRetriedSourceDelete(second, new FeedFollow { UserId = user, LibraryId = library, FeedSourceId = raced2, CreatedAt = Night },
            host.Db.ConnectionString!);

        HousekeepingStepSkippedException skipped;
        await using (var retention = RetentionContexts(host, retry).CreateDbContext())
        {
            await using var housekeeping = await retention.Database.BeginTransactionAsync(Ct);
            try
            {
                var run = await RunWhileAFollowCommitsAsync(host, retention,
                    new FeedFollow { UserId = user, LibraryId = library, FeedSourceId = raced1, CreatedAt = Night });
                skipped = await Assert.ThrowsAsync<HousekeepingStepSkippedException>(() => run);
            }
            finally
            {
                await retry.CommitterFinishedAsync();
            }
            await housekeeping.RollbackAsync(Ct);
        }

        Assert.Equal(1, retry.Fired);
        Assert.True(host.Host.Services.GetRequiredService<IDatabaseProvider>().IsForeignKeyViolation(skipped.InnerException!));
        await using var check = await host.ContextAsync();
        Assert.Equal(sources.Order(), (await check.FeedSources.AsNoTracking().Select(s => s.Id).ToListAsync(Ct)).Order());
        Assert.Equal(["control.a", "raced1.a", "raced2.a"],
            (await check.FeedEntries.AsNoTracking().Select(e => e.ExternalId).ToListAsync(Ct)).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { (user, library, raced1), (user, library, raced2) }.Order(),
            (await check.FeedFollows.AsNoTracking().ToListAsync(Ct)).Select(f => (f.UserId, f.LibraryId, f.FeedSourceId)).Order());
    }

    /// <summary>
    /// On the second <c>DELETE</c> on <c>FeedSource</c> (the retry): inserts <paramref name="follow"/> uncommitted in
    /// <paramref name="db"/> and starts a committer that commits it once that <c>DELETE</c> waits on it. Never awaits the
    /// committer: the retried <c>DELETE</c> only runs after this interceptor returns.
    /// </summary>
    private sealed partial class FollowOnRetriedSourceDelete(SnugshelfDbContext db, FeedFollow follow, string connectionString) : DbCommandInterceptor
    {
        private int _deletes;
        private int _fired;
        private Task _committer = Task.CompletedTask;

        public int Fired => Volatile.Read(ref _fired);

        public Task CommitterFinishedAsync() => Volatile.Read(ref _committer);

        [GeneratedRegex("DELETE FROM \"FeedSource\"", RegexOptions.IgnoreCase)]
        private static partial Regex SourceDelete();

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!SourceDelete().IsMatch(command.CommandText) || Interlocked.Increment(ref _deletes) != 2)
                return result;
            Interlocked.Exchange(ref _fired, 1);
            var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            db.FeedFollows.Add(follow);
            await db.SaveChangesAsync(cancellationToken);
            Volatile.Write(ref _committer, Task.Run(async () =>
            {
                await using (transaction)
                {
                    await WaitForBlockedSourceDeleteAsync(connectionString, Ct);
                    await transaction.CommitAsync(Ct);
                }
            }, Ct));
            return result;
        }
    }

    /// <summary>Runs the hook once, right before the first <c>DELETE</c> on the table <c>FeedSource</c> executes.</summary>
    private sealed partial class OnceBeforeSourceDelete(Func<Task> hook) : DbCommandInterceptor
    {
        private int _fired;

        public int Fired => Volatile.Read(ref _fired);

        [GeneratedRegex("DELETE FROM \"FeedSource\"", RegexOptions.IgnoreCase)]
        private static partial Regex SourceDelete();

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (SourceDelete().IsMatch(command.CommandText) && Interlocked.Exchange(ref _fired, 1) == 0)
                await hook();
            return result;
        }
    }

    private sealed class GateJob : IJobHandler
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Kind => JobKinds.FeedFetch;

        public Task RunAsync(IJobContext context, CancellationToken cancellationToken) => Release.Task.WaitAsync(cancellationToken);
    }

    private static async Task<Guid> FollowedSourceAsync(ItemHost host)
    {
        var library = await LibraryAsync(host.ContextAsync, "Casts", Night);
        var user = await host.AddUserAsync();
        var source = await SourceAsync(host.ContextAsync, "feed-1", addonId: "org.example.gone");
        await FollowAsync(host.ContextAsync, user, library, source, Night);
        return source;
    }

    private static async Task<List<Job>> FetchJobsAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.FeedFetch).OrderBy(j => j.Id).ToListAsync(Ct);
    }

    private static async Task<List<Job>> WaitForFetchJobsAsync(ItemHost host, int count)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            var jobs = await FetchJobsAsync(host);
            if ((jobs.Count >= count && jobs.All(j => j.State == JobState.Succeeded)) || DateTime.UtcNow > deadline)
                return jobs;
            await Task.Delay(20, Ct);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_timer_enqueues_one_run_a_minute_after_the_start_and_then_one_per_configured_interval(DatabaseKind kind)
    {
        var clock = new FakeTimeProvider(Night);
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using var host = await AddonFixtures.StartAsync(db, s => s.AddSingleton<TimeProvider>(clock), ("Feeds:FetchInterval", "00:15:00"));
        await FollowedSourceAsync(host);

        clock.Advance(FeedFetchTicker.FirstRun);
        var first = await WaitForFetchJobsAsync(host, 1);
        clock.Advance(TimeSpan.FromMinutes(15));
        var second = await WaitForFetchJobsAsync(host, 2);

        Assert.Equal([(JobState.Succeeded, (Guid?)null)], first.Select(j => (j.State, j.TargetId)));
        Assert.Equal([(JobState.Succeeded, (Guid?)null), (JobState.Succeeded, null)], second.Select(j => (j.State, j.TargetId)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_timer_run_needs_a_follow_and_never_queues_beside_another_timer_run_while_a_targeted_run_does_not_hold_it(DatabaseKind kind)
    {
        var gate = new GateJob();
        await using var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<TimeProvider>(new FakeTimeProvider(Night));
            s.AddSingleton<IJobHandler>(gate);
        });
        try
        {
            var scheduler = host.Host.Services.GetRequiredService<FeedFetchScheduler>();
            var withoutFollow = await scheduler.EnqueueIfDueAsync(Ct);
            var source = await FollowedSourceAsync(host);
            var targeted = await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(FeedFetchJobParameters.For(source), Ct);
            await host.WaitForJobAsync(targeted.JobId, JobState.Running);

            var beside = await scheduler.EnqueueIfDueAsync(Ct);
            var second = await scheduler.EnqueueIfDueAsync(Ct);
            var queued = await FetchJobsAsync(host);
            gate.Release.SetResult();
            await host.WaitForIdleAsync(JobKinds.FeedFetch);

            Assert.Equal((false, true, false), (withoutFollow, beside, second));
            Assert.Equal([((Guid?)source, JobState.Running), (null, JobState.Queued)], queued.Select(j => (j.TargetId, j.State)));
            Assert.Equal(2, (await FetchJobsAsync(host)).Count);
        }
        finally
        {
            gate.Release.TrySetResult();
        }
    }
}
