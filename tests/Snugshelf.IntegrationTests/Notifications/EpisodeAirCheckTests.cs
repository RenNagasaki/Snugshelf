using System.Text.Json.Nodes;
using Snugshelf.Core.Catalogue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Requests;
using Snugshelf.Data.Notifications;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Notifications;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Notifications;

/// <summary>
/// <c>episode-air-check</c> (D155 (e), D169 (11)) against recorded TMDB answers and the fixture addon's <c>bookdb</c>, with
/// <c>Server:TimeZone</c> Europe/Berlin. Both providers.
/// </summary>
public sealed class EpisodeAirCheckTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeWeb Tmdb() => new FakeWeb()
        .Json("/3/tv/95396", """
            {"id": 95396, "name": "Severance", "first_air_date": "2022-02-18", "original_language": "en", "genres": [],
             "seasons": [
               {"season_number": 0, "name": "Specials", "episode_count": 1, "air_date": "2026-12-10"},
               {"season_number": 1, "name": "Season 1", "episode_count": 9, "air_date": "2022-02-18"},
               {"season_number": 2, "name": "Season 2", "episode_count": 3, "air_date": "2026-11-20"}]}
            """)
        .Json("/3/tv/95396/season/2", """
            {"name": "Season 2", "episodes": [
              {"id": 1, "episode_number": 1, "name": "Before", "air_date": "2026-12-09"},
              {"id": 2, "episode_number": 2, "name": "Twin A", "air_date": "2026-12-10"},
              {"id": 3, "episode_number": 3, "name": "Twin B", "air_date": "2026-12-10"},
              {"id": 4, "episode_number": 4, "name": "Later", "air_date": "2026-12-13"}]}
            """)
        .Json("/3/tv/200", """
            {"id": 200, "name": "Wished", "first_air_date": "2026-12-01", "original_language": "en", "genres": [],
             "seasons": [{"season_number": 1, "name": "Season 1", "episode_count": 2, "air_date": "2026-12-01"}]}
            """)
        .Json("/3/tv/200/season/1", """
            {"name": "Season 1", "episodes": [
              {"id": 21, "episode_number": 1, "name": "Eve", "air_date": "2026-12-11"},
              {"id": 22, "episode_number": 2, "name": "Day", "air_date": "2026-12-12"}]}
            """);

    private static EpisodeAirCheckJob Job(ItemHost host, FakeTimeProvider time, string zone)
    {
        var services = host.Host.Services;
        return new EpisodeAirCheckJob(
            services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<Snugshelf.Data.SnugshelfDbContext>>(),
            services.GetRequiredService<CatalogueAccess>(),
            services.GetRequiredService<IItemVisibilityCache>(),
            services.GetRequiredService<INotificationPublisher>(),
            new SnugshelfSettings { Server = new Snugshelf.Core.Configuration.ServerSettings { TimeZone = zone } },
            time,
            services.GetRequiredService<ILogger<EpisodeAirCheckJob>>(),
            services.GetRequiredService<IItemKinds>());
    }

    private static async Task<(Guid Show, Guid Library, Guid Watcher, Guid Wisher)> SeedAsync(ItemHost host)
    {
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Severance");
        var watcher = await host.AddUserAsync();
        var wisher = await host.AddUserAsync();
        await using var db = await host.ContextAsync();
        db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tmdb", Value = "95396" });
        db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = watcher, LibraryId = library.Id });
        db.UserItemStates.Add(new UserItemState { UserId = watcher, ItemId = show.Id, WatchlistAddedAt = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero) });
        // 23:30 UTC on the 11th is the 12th in Berlin: the episode of the 11th aired before this wish.
        db.WatchlistWishes.Add(new WatchlistWish
        {
            UserId = wisher, Kind = DiscoverKind.Show, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "200", Title = "Wished", AddedAt = new DateTimeOffset(2026, 12, 11, 23, 30, 0, TimeSpan.Zero),
        });
        await db.SaveChangesAsync(Ct);
        return (show.Id, library.Id, watcher, wisher);
    }

    private static async Task SetCheckedThroughAsync(ItemHost host, DateOnly? date)
    {
        await using var db = await host.ContextAsync();
        await db.ServerSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.EpisodeAirCheckedThrough, date), Ct);
    }

    private static async Task<DateOnly?> CheckedThroughAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.ServerSettings.AsNoTracking().Select(s => s.EpisodeAirCheckedThrough).SingleAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_first_run_only_records_today_and_notifies_nothing(DatabaseKind kind)
    {
        var web = Tmdb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        await SeedAsync(host);
        await SetCheckedThroughAsync(host, null);

        var counters = await Job(host, new FakeTimeProvider(Now), "Europe/Berlin").CheckAsync(Ct);

        Assert.Equal(0, counters["notifications"]);
        Assert.Equal(new DateOnly(2026, 12, 12), await CheckedThroughAsync(host));
        Assert.Equal(0, web.Calls);
        await using var db = await host.ContextAsync();
        Assert.Equal(0, await db.UserNotifications.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Episodes_in_the_window_notify_each_watcher_once_from_the_watchlist_date_on(DatabaseKind kind)
    {
        var web = Tmdb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var (show, library, watcher, wisher) = await SeedAsync(host);
        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));
        var job = Job(host, new FakeTimeProvider(Now), "Europe/Berlin");

        var counters = await job.CheckAsync(Ct);

        await using var db = await host.ContextAsync();
        var rows = await db.UserNotifications.AsNoTracking().OrderBy(n => n.DedupeKey).ToListAsync(Ct);
        // Twin A and B on one date: two rows. "Before" aired before the watcher's date, "Eve" before the wish's date in
        // Berlin, "Later" after today; specials never notify, a season replaced before the window is not fetched.
        Assert.Equal(
        [
            (wisher, "aired:200:1x2", (Guid?)null, (Guid?)null, "200"),
            (watcher, "aired:95396:2x2", (Guid?)show, (Guid?)library, "95396"),
            (watcher, "aired:95396:2x3", (Guid?)show, (Guid?)library, "95396"),
        ], rows.Select(r => (r.UserId, r.DedupeKey, r.TargetItemId, r.TargetLibraryId, r.TargetCatalogueKey!)));
        Assert.All(rows, r => Assert.Equal((NotificationKinds.EpisodeAired, (DiscoverKind?)DiscoverKind.Show), (r.Kind, r.TargetKind)));
        Assert.Equal((3L, 2L), (counters["notifications"], counters["shows"]));
        Assert.Equal(new DateOnly(2026, 12, 12), await CheckedThroughAsync(host));
        Assert.DoesNotContain(web.Requests, r => r.StartsWith("/3/tv/95396/season/1", StringComparison.Ordinal));

        var viewer = await host.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(watcher, Ct);
        var page = await host.Host.Services.GetRequiredService<NotificationService>().ListAsync(viewer!, null, 30, Ct);
        Assert.Equal(
            [("Severance", "2", "3", "2026-12-10", show.ToString("D")), ("Severance", "2", "2", "2026-12-10", show.ToString("D"))],
            page!.Items.Select(i => (i.Title!, i.Details["season"], i.Details["episode"], i.Details["airDate"], i.Details["showId"])));
        var wisherView = await host.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(wisher, Ct);
        var wisherPage = await host.Host.Services.GetRequiredService<NotificationService>().ListAsync(wisherView!, null, 30, Ct);
        Assert.Equal([("Wished", "1", "2")], wisherPage!.Items.Select(i => (i.Title!, i.Details["season"], i.Details["episode"])));

        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));
        var again = await job.CheckAsync(Ct);
        Assert.Equal(0, again["notifications"]);
        Assert.Equal(3, await db.UserNotifications.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Aired_notifications_from_before_the_upgrade_are_not_created_again(DatabaseKind kind)
    {
        var web = Tmdb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var (show, library, watcher, wisher) = await SeedAsync(host);
        var before = new DateTimeOffset(2026, 12, 11, 6, 0, 0, TimeSpan.Zero);
        // The rows as the CatalogueIds migration leaves them: today's dedupe key and payload, target tmdb plus the old TargetTmdbId.
        UserNotification Old(Guid user, string dedupeKey, Guid? item, Guid? lib, string key, int season, int episode, DateTimeOffset? readAt, DateTimeOffset? deletedAt) => new()
        {
            UserId = user, Kind = NotificationKinds.EpisodeAired, DedupeKey = dedupeKey, TargetItemId = item, TargetLibraryId = lib, TargetKind = DiscoverKind.Show,
            TargetCatalogueProvider = "tmdb", TargetCatalogueKey = key, CreatedAt = before, ReadAt = readAt, DeletedAt = deletedAt,
            PayloadJson = $$"""{"tmdbId":"{{key}}","season":{{season}},"episode":{{episode}},"airDate":"2026-12-10"}""",
        };
        await using (var db = await host.ContextAsync())
        {
            db.UserNotifications.AddRange(
                Old(watcher, "aired:95396:2x2", show, library, "95396", 2, 2, readAt: before, deletedAt: null),
                Old(watcher, "aired:95396:2x3", show, library, "95396", 2, 3, readAt: null, deletedAt: before),
                Old(wisher, "aired:200:1x2", null, null, "200", 1, 2, readAt: null, deletedAt: null));
            await db.SaveChangesAsync(Ct);
        }
        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));

        var counters = await Job(host, new FakeTimeProvider(Now), "Europe/Berlin").CheckAsync(Ct);

        Assert.Equal(0, counters["notifications"]);
        await using var check = await host.ContextAsync();
        var rows = await check.UserNotifications.AsNoTracking().OrderBy(n => n.DedupeKey).ToListAsync(Ct);
        Assert.Equal(
        [
            (wisher, "aired:200:1x2", before, (DateTimeOffset?)null, (DateTimeOffset?)null),
            (watcher, "aired:95396:2x2", before, (DateTimeOffset?)before, (DateTimeOffset?)null),
            (watcher, "aired:95396:2x3", before, (DateTimeOffset?)null, (DateTimeOffset?)before),
        ], rows.Select(r => (r.UserId, r.DedupeKey, r.CreatedAt, r.ReadAt, r.DeletedAt)));
        var viewer = await host.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(watcher, Ct);
        var page = await host.Host.Services.GetRequiredService<NotificationService>().ListAsync(viewer!, null, 30, Ct);
        Assert.Equal([("Severance", "2", "2", "tmdb:95396")], page!.Items.Select(i => (i.Title!, i.Details["season"], i.Details["episode"], i.Target.CatalogueId?.ToString())));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task In_utc_the_wish_of_the_11th_also_gets_the_episode_of_the_11th(DatabaseKind kind)
    {
        var web = Tmdb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var (_, _, _, wisher) = await SeedAsync(host);
        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));

        await Job(host, new FakeTimeProvider(Now), "UTC").CheckAsync(Ct);

        await using var db = await host.ContextAsync();
        Assert.Equal(["aired:200:1x1", "aired:200:1x2"],
            await db.UserNotifications.AsNoTracking().Where(n => n.UserId == wisher).OrderBy(n => n.DedupeKey).Select(n => n.DedupeKey).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Tmdb_down_fails_the_run_and_keeps_the_window(DatabaseKind kind)
    {
        var web = Tmdb();
        web.Down = true;
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        await SeedAsync(host);
        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));

        var failure = await Assert.ThrowsAsync<Snugshelf.Core.Jobs.JobFailedException>(() => Job(host, new FakeTimeProvider(Now), "Europe/Berlin").CheckAsync(Ct));

        Assert.Equal("metadata.provider_unavailable", failure.Code);
        Assert.Equal(new DateOnly(2026, 12, 8), await CheckedThroughAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_catalogue_provider_the_check_only_moves_its_date(DatabaseKind kind)
    {
        var web = Tmdb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web, withTmdb: false));
        await SeedAsync(host);
        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));

        var counters = await Job(host, new FakeTimeProvider(Now), "Europe/Berlin").CheckAsync(Ct);

        Assert.Equal(
            new Dictionary<string, long> { ["shows"] = 0, ["episodes"] = 0, ["notifications"] = 0, ["catalogue-missing"] = 1 },
            counters);
        Assert.Equal(new DateOnly(2026, 12, 12), await CheckedThroughAsync(host));
        Assert.Equal(0, web.Calls);
        await using var db = await host.ContextAsync();
        Assert.Equal(0, await db.UserNotifications.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_watched_bookdb_wish_notifies_once_with_the_provider_in_the_dedupe_key_and_the_catalogue_id(DatabaseKind kind)
    {
        var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(database, AddonFixture.Library);
        await using var host = await AddonFixtures.StartAsync(database, s => FakeProviders.Use(s, new FakeWeb(), withTmdb: false));
        var wisher = await host.AddUserAsync();
        await using (var seed = await host.ContextAsync())
        {
            seed.WatchlistWishes.AddRange(
                new WatchlistWish { UserId = wisher, Kind = DiscoverKind.Show, CatalogueProvider = "bookdb", CatalogueKey = "long-road", Title = "The Long Road", AddedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero) },
                new WatchlistWish { UserId = wisher, Kind = DiscoverKind.Show, CatalogueProvider = "bookdb", CatalogueKey = "harbour", Title = "Harbour Tales", AddedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero) });
            await seed.SaveChangesAsync(Ct);
        }
        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));
        var job = Job(host, new FakeTimeProvider(Now), "Europe/Berlin");

        var counters = await job.CheckAsync(Ct);

        await using var db = await host.ContextAsync();
        var row = Assert.Single(await db.UserNotifications.AsNoTracking().ToListAsync(Ct));
        Assert.Equal((wisher, NotificationKinds.EpisodeAired, "aired:bookdb:long-road:1x1", "bookdb", "long-road", (Guid?)null),
            (row.UserId, row.Kind, row.DedupeKey, row.TargetCatalogueProvider!, row.TargetCatalogueKey!, row.TargetItemId));
        var payload = JsonNode.Parse(row.PayloadJson)!.AsObject();
        Assert.Equal(("bookdb:long-road", 1, 1, "2026-12-12", false),
            (payload[EpisodeAirCheckJob.CatalogueIdPayloadKey]!.GetValue<string>(), payload["season"]!.GetValue<int>(), payload["episode"]!.GetValue<int>(),
                payload["airDate"]!.GetValue<string>(), payload.ContainsKey("tmdbId")));
        Assert.Equal((1L, 2L, 1L), (counters["notifications"], counters["shows"], counters["episodes"]));

        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));
        var again = await job.CheckAsync(Ct);
        Assert.Equal(0, again["notifications"]);
        Assert.Equal(1, await db.UserNotifications.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task While_tmdb_is_not_registered_a_show_keeps_its_tmdb_id_and_is_not_asked_of_another_provider(DatabaseKind kind)
    {
        var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await AddonFixtures.InstallAsync(database, AddonFixture.Library);
        await using var host = await AddonFixtures.StartAsync(database, AbsentReservedProviderTests.WithoutTmdb);
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var both = await host.AddItemAsync(library.Id, VideoKinds.Show, "Both");
        var bookdbOnly = await host.AddItemAsync(library.Id, VideoKinds.Show, "Bookdb only");
        var watcher = await host.AddUserAsync();
        await using (var seed = await host.ContextAsync())
        {
            seed.ExternalIds.AddRange(
                new ExternalId { ItemId = both.Id, Provider = "tmdb", Value = "95396" },
                new ExternalId { ItemId = both.Id, Provider = "bookdb", Value = "long-road" },
                new ExternalId { ItemId = bookdbOnly.Id, Provider = "bookdb", Value = "long-road" });
            seed.UserLibraryAccess.Add(new UserLibraryAccess { UserId = watcher, LibraryId = library.Id });
            seed.UserItemStates.AddRange(
                new UserItemState { UserId = watcher, ItemId = both.Id, WatchlistAddedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero) },
                new UserItemState { UserId = watcher, ItemId = bookdbOnly.Id, WatchlistAddedAt = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero) });
            await seed.SaveChangesAsync(Ct);
        }
        await SetCheckedThroughAsync(host, new DateOnly(2026, 12, 8));

        var counters = await Job(host, new FakeTimeProvider(Now), "Europe/Berlin").CheckAsync(Ct);

        Assert.Equal((1L, 1L), (counters["shows"], counters["notifications"]));
        await using var db = await host.ContextAsync();
        var row = Assert.Single(await db.UserNotifications.AsNoTracking().ToListAsync(Ct));
        Assert.Equal(("aired:bookdb:long-road:1x1", (Guid?)bookdbOnly.Id), (row.DedupeKey, row.TargetItemId));
    }
}
