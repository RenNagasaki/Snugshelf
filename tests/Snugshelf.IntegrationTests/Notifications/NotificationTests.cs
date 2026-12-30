using Snugshelf.Core.Catalogue;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notifications;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Notifications;

/// <summary>
/// The notification box (D155): publisher dedupe and switches, list visibility, read, delete, paging, prefs and
/// retention. Both providers.
/// </summary>
public sealed class NotificationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static INotificationPublisher Publisher(ItemHost host) => host.Host.Services.GetRequiredService<INotificationPublisher>();

    private static NotificationDraft Draft(Guid user, string key, string kind = NotificationKinds.RequestAvailable, Guid? item = null, Guid? library = null,
        string? tmdbId = null, int? ageRating = null) =>
        new(user, kind, key, TargetItemId: item, TargetLibraryId: library, TargetKind: tmdbId is null ? null : DiscoverKind.Movie, TargetCatalogueId: tmdbId is null ? null : CatalogueId.Create("tmdb", tmdbId),
            TargetAgeRating: ageRating);

    private static async Task<NotificationPage> ListAsync(ItemHost host, Guid user, string query = "") =>
        await host.ReadAsync<NotificationPage>(await host.SendAsync(HttpMethod.Get, "/notifications" + query, userId: user));

    private static async Task<SseReader> EventsAsync(ItemHost host, Guid user)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Authorization = TestAuth.User(user);
        var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reader = new SseReader(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("connected", (await reader.ReadAsync(Ct)).Comment);
        return reader;
    }

    private static async Task<(string Event, JsonElement Data)> NextEventAsync(SseReader reader)
    {
        var item = await reader.ReadEventAsync(Ct);
        return (item.Event!, JsonDocument.Parse(item.Data!).RootElement);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_parallel_duplicate_publish_creates_one_row(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var publisher = Publisher(host);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => publisher.PublishAsync(Draft(user, "request:1:standard"), Ct), Ct)));

        Assert.Equal(1, results.Count(r => r));
        await using var db = await host.ContextAsync();
        Assert.Equal(1, await db.UserNotifications.CountAsync(n => n.UserId == user, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_notification_stays_deleted_when_its_event_fires_again(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        Assert.True(await Publisher(host).PublishAsync(Draft(user, "request:1:standard"), Ct));
        var id = Assert.Single((await ListAsync(host, user)).Items).Id;

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/notifications/{id}", userId: user)).StatusCode);
        Assert.False(await Publisher(host).PublishAsync(Draft(user, "request:1:standard"), Ct));

        var page = await ListAsync(host, user);
        Assert.Equal((0, 0), (page.Items.Count, page.Unread));
        await using var db = await host.ContextAsync();
        var row = await db.UserNotifications.AsNoTracking().SingleAsync(n => n.UserId == user, Ct);
        Assert.Equal(id, row.Id);
        Assert.NotNull(row.DeletedAt);
        var again = await host.SendAsync(HttpMethod.Delete, $"/notifications/{id}", userId: user);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal("notification.not_found", await ItemHost.CodeAsync(again));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_switched_off_kind_creates_no_row_and_no_event(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        using var reader = await EventsAsync(host, user);

        var stored = await host.ReadAsync<NotificationPrefsView>(
            await host.SendAsync(HttpMethod.Put, "/users/me/notification-prefs", new { off = new[] { "episode-aired" } }, user));
        Assert.Equal(["episode-aired"], stored.Off);
        Assert.Equal([.. NotificationKinds.Core, AddonFixtures.YouTubeId + ":video"], stored.Kinds);
        var prefsEvent = await NextEventAsync(reader);
        Assert.Equal(("notification-prefs", "episode-aired"), (prefsEvent.Event, prefsEvent.Data.GetProperty("off")[0].GetString()));

        Assert.False(await Publisher(host).PublishAsync(Draft(user, "aired:1:1x1", NotificationKinds.EpisodeAired, tmdbId: "1"), Ct));
        Assert.True(await Publisher(host).PublishAsync(Draft(user, "request:2:standard"), Ct));

        // The next event belongs to the kind still on: the switched-off one published nothing.
        var created = await NextEventAsync(reader);
        await using var db = await host.ContextAsync();
        var row = await db.UserNotifications.AsNoTracking().SingleAsync(n => n.UserId == user, Ct);
        Assert.Equal(("notification", "created", row.Id.ToString("D")),
            (created.Event, created.Data.GetProperty("change").GetString(), created.Data.GetProperty("notificationId").GetString()));
        Assert.Equal(NotificationKinds.RequestAvailable, row.Kind);
        var read = await host.ReadAsync<NotificationPrefsView>(await host.SendAsync(HttpMethod.Get, "/users/me/notification-prefs", userId: user));
        Assert.Equal(["episode-aired"], read.Off);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_invisible_target_is_neither_listed_nor_counted(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Heat");
        var user = await host.AddUserAsync();
        await Publisher(host).PublishAsync(Draft(user, "request:1:standard", item: movie.Id, library: library.Id, tmdbId: "949"), Ct);
        await Publisher(host).PublishAsync(Draft(user, "request:2:standard", library: library.Id), Ct);

        var hidden = await ListAsync(host, user);
        Assert.Equal((0, 0), (hidden.Items.Count, hidden.Unread));

        await using (var db = await host.ContextAsync())
        {
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user, LibraryId = library.Id });
            await db.SaveChangesAsync(Ct);
        }
        host.Host.Services.GetRequiredService<IItemVisibilityCache>().InvalidateUser(user);

        var shown = await ListAsync(host, user);
        Assert.Equal(2, shown.Unread);
        Assert.Equal([(Guid?)null, movie.Id], shown.Items.Select(i => i.Target.ItemId));
        Assert.Equal(("Heat", "standard"), (shown.Items[1].Title, shown.Items[1].Details["quality"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_discover_target_follows_the_age_limit_and_the_unrated_policy(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            var row = await db.Users.SingleAsync(u => u.Id == user, Ct);
            row.MaxAge = 12;
            row.UnratedPolicy = UnratedPolicy.Hide;
            await db.SaveChangesAsync(Ct);
        }
        host.Host.Services.GetRequiredService<IItemVisibilityCache>().InvalidateUser(user);
        await Publisher(host).PublishAsync(Draft(user, "request:16:standard", tmdbId: "16", ageRating: 16), Ct);
        await Publisher(host).PublishAsync(Draft(user, "request:12:standard", tmdbId: "12", ageRating: 12), Ct);
        await Publisher(host).PublishAsync(Draft(user, "request:none:standard", tmdbId: "99"), Ct);

        var page = await ListAsync(host, user);

        Assert.Equal(1, page.Unread);
        Assert.Equal(["tmdb:12"], page.Items.Select(i => i.Target.CatalogueId?.ToString()));
        using var wire = JsonDocument.Parse(await (await host.SendAsync(HttpMethod.Get, "/notifications", userId: user)).Content.ReadAsStringAsync(Ct));
        var target = wire.RootElement.GetProperty("items")[0].GetProperty("target");
        Assert.Equal(("movie", "tmdb:12", false), (target.GetProperty("kind").GetString(), target.GetProperty("catalogueId").GetString(), target.TryGetProperty("tmdbId", out _)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Pages_read_marks_and_read_all_keep_the_count(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        foreach (var key in new[] { "a", "b", "c" })
            await Publisher(host).PublishAsync(Draft(user, key), Ct);
        await Publisher(host).PublishAsync(Draft(other, "a"), Ct);

        var first = await ListAsync(host, user, "?limit=2");
        Assert.Equal((2, 3), (first.Items.Count, first.Unread));
        var second = await ListAsync(host, user, "?limit=2&before=" + first.NextBefore);
        Assert.Null(second.NextBefore);
        var ids = first.Items.Concat(second.Items).Select(i => i.Id).ToList();
        await using (var db = await host.ContextAsync())
        {
            var newestFirst = await db.UserNotifications.AsNoTracking().Where(n => n.UserId == user)
                .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Select(n => n.Id).ToListAsync(Ct);
            Assert.Equal(newestFirst, ids);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Post, $"/notifications/{ids[0]}/read", userId: user)).StatusCode);
        var afterRead = await ListAsync(host, user);
        Assert.Equal((2, true, false), (afterRead.Unread, afterRead.Items[0].Read, afterRead.Items[1].Read));
        var foreign = await host.SendAsync(HttpMethod.Post, $"/notifications/{ids[1]}/read", userId: other);
        Assert.Equal((HttpStatusCode.NotFound, "notification.not_found"), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Post, "/notifications/read-all", userId: user)).StatusCode);
        Assert.Equal(0, (await ListAsync(host, user)).Unread);
        Assert.Equal(1, (await ListAsync(host, other)).Unread);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_list_carries_the_line_of_each_entry_in_the_request_language(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Heat");
        var user = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
        {
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user, LibraryId = library.Id });
            await db.SaveChangesAsync(Ct);
        }
        host.Host.Services.GetRequiredService<IItemVisibilityCache>().InvalidateUser(user);
        await Publisher(host).PublishAsync(Draft(user, "request:1:4k", item: movie.Id, library: library.Id), Ct);
        await Publisher(host).PublishAsync(Draft(user, "request:2:standard"), Ct);

        async Task<string?[]> LinesAsync(string language)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications");
            request.Headers.Authorization = TestAuth.User(user);
            request.Headers.AcceptLanguage.ParseAdd(language);
            using var response = await host.Client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("text").GetString())];
        }

        Assert.Equal(["Ein Titel steht jetzt im Regal.", "Heat steht jetzt im Regal."], await LinesAsync("de"));
        await using (var db = await host.ContextAsync())
            await db.UserNotifications.Where(n => n.DedupeKey == "request:1:4k").ExecuteUpdateAsync(u => u.SetProperty(n => n.PayloadJson, """{"is4K":true}"""), Ct);
        Assert.Equal(["A title is on the shelf now.", "Heat is on the shelf in 4K now."], await LinesAsync("en"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invalid_list_parameters_and_prefs_are_400(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await host.SendAsync(HttpMethod.Put, "/users/me/notification-prefs", new { off = new[] { "recommendation" } }, user);

        foreach (var query in new[] { "?limit=0", "?limit=101", "?before=nope" })
        {
            var response = await host.SendAsync(HttpMethod.Get, "/notifications" + query, userId: user);
            Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        foreach (var body in new object[] { new { off = new[] { "unknown" } }, new { off = new[] { "recommendation", "recommendation" } }, new { } })
        {
            var response = await host.SendAsync(HttpMethod.Put, "/users/me/notification-prefs", body, user);
            Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        var kept = await host.ReadAsync<NotificationPrefsView>(await host.SendAsync(HttpMethod.Get, "/users/me/notification-prefs", userId: user));
        Assert.Equal(["recommendation"], kept.Off);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Housekeeping_keeps_the_newest_500_per_user_and_nothing_older_than_90_days(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var busy = await host.AddUserAsync();
        var quiet = await host.AddUserAsync();
        var now = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        await using (var db = await host.ContextAsync())
        {
            for (var i = 0; i < NotificationRetentionStep.MaxPerUser + 3; i++)
                db.UserNotifications.Add(Row(busy, $"n{i}", now.AddMinutes(-i)));
            db.UserNotifications.Add(Row(quiet, "young", now.AddDays(-89)));
            db.UserNotifications.Add(Row(quiet, "old", now.AddDays(-91)));
            db.UserNotifications.Add(Row(quiet, "old-deleted", now.AddDays(-95), deleted: now.AddDays(-94)));
            await db.SaveChangesAsync(Ct);
        }
        var step = host.Host.Services.GetServices<IHousekeepingStep>().OfType<NotificationRetentionStep>().Single();

        var deleted = 0;
        HousekeepingStepResult result;
        do
        {
            await using var db = await host.ContextAsync();
            result = await step.RunAsync(db, new HousekeepingContext(now), Ct);
            deleted += result.Deleted;
        }
        while (result.More);

        Assert.Equal(5, deleted);
        await using var check = await host.ContextAsync();
        var busyKeys = await check.UserNotifications.AsNoTracking().Where(n => n.UserId == busy).Select(n => n.DedupeKey).ToListAsync(Ct);
        Assert.Equal(Enumerable.Range(0, NotificationRetentionStep.MaxPerUser).Select(i => $"n{i}").Order(), busyKeys.Order());
        Assert.Equal(["young"], await check.UserNotifications.AsNoTracking().Where(n => n.UserId == quiet).Select(n => n.DedupeKey).ToListAsync(Ct));

        static UserNotification Row(Guid user, string key, DateTimeOffset at, DateTimeOffset? deleted = null) =>
            new() { UserId = user, Kind = NotificationKinds.RequestAvailable, DedupeKey = key, CreatedAt = at, DeletedAt = deleted };
    }
}
