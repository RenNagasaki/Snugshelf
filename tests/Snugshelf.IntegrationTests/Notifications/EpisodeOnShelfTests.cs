using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Notifications;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Notifications;

/// <summary><c>episode-on-shelf</c> (D155 (e)) through a real scan: <c>ItemsCreated</c> to the watchers who can see the episode. Both providers.</summary>
public sealed class EpisodeOnShelfTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_new_episode_notifies_only_watchers_who_can_see_it_and_a_rescan_notifies_nobody(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var created = new ConcurrentQueue<ItemsCreated>();
        using var subscription = h.Host.Services.GetRequiredService<IEventBus>().Subscribe<ItemsCreated>(created.Enqueue);
        var root = h.Folder("shows");
        ScanHarness.Write(root, "Dark (2017)/Season 01/Dark - S01E01.mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Shows, root);
        await h.ScanAsync(library.Id);

        Guid show;
        Guid firstEpisode;
        Guid watcher, blind, late;
        await using (var db = await h.ContextAsync())
        {
            show = await db.Items.Where(i => i.Kind == VideoKinds.Show).Select(i => i.Id).SingleAsync(Ct);
            firstEpisode = await db.Items.Where(i => i.Kind == VideoKinds.Episode).Select(i => i.Id).SingleAsync(Ct);
            watcher = AddUser(db, library.Id);
            blind = AddUser(db, null);
            late = AddUser(db, library.Id);
            var now = h.Time.GetUtcNow();
            db.UserItemStates.AddRange(
                new UserItemState { UserId = watcher, ItemId = show, WatchlistAddedAt = now },
                new UserItemState { UserId = blind, ItemId = show, WatchlistAddedAt = now },
                new UserItemState { UserId = late, ItemId = show, WatchlistAddedAt = now.AddHours(1) });
            await db.SaveChangesAsync(Ct);
        }

        h.Time.Advance(TimeSpan.FromMinutes(1));
        ScanHarness.Write(root, "Dark (2017)/Season 01/Dark - S01E02.mkv");
        await h.ScanAsync(library.Id);
        await WaitForRowsAsync(h, 1);
        // Run the same event once more to its end: the subscriber's task may still be on the other watchers.
        var notifier = h.Host.Services.GetRequiredService<Snugshelf.Metadata.Notifications.EpisodeOnShelfNotifier>();
        Assert.Equal(0, await notifier.NotifyAsync(created.Last(), Ct));
        List<UserNotification> rows;
        await using (var db = await h.ContextAsync())
            rows = await db.UserNotifications.AsNoTracking().ToListAsync(Ct);

        Guid secondEpisode;
        await using (var db = await h.ContextAsync())
            secondEpisode = await db.Items.Where(i => i.Kind == VideoKinds.Episode && i.Id != firstEpisode).Select(i => i.Id).SingleAsync(Ct);
        Assert.Equal([(watcher, NotificationKinds.EpisodeOnShelf, $"episode:{secondEpisode:D}", (Guid?)secondEpisode, (Guid?)library.Id)],
            rows.Select(r => (r.UserId, r.Kind, r.DedupeKey, r.TargetItemId, r.TargetLibraryId)));

        var viewer = await h.Host.Services.GetRequiredService<IItemVisibilityCache>().GetViewerAsync(watcher, Ct);
        var page = await h.Host.Services.GetRequiredService<NotificationService>().ListAsync(viewer!, null, 30, Ct);
        var entry = Assert.Single(page!.Items);
        Assert.Equal(("Dark", show.ToString("D"), "1", "2"),
            (entry.Title, entry.Details[NotificationDetailKeys.ShowId], entry.Details[NotificationDetailKeys.Season], entry.Details[NotificationDetailKeys.Episode]));

        // A changed old episode is re-scanned, not created: no ItemsCreated and no new notification.
        created.Clear();
        h.Time.Advance(TimeSpan.FromMinutes(1));
        ScanHarness.Write(root, "Dark (2017)/Season 01/Dark - S01E01.mkv", "changed content", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await h.ScanAsync(library.Id);
        Assert.Empty(created);
        await using var check = await h.ContextAsync();
        Assert.Equal(1, await check.UserNotifications.CountAsync(Ct));
    }

    private static Guid AddUser(Snugshelf.Data.SnugshelfDbContext db, Guid? library)
    {
        var name = "u" + Guid.NewGuid().ToString("N")[..8];
        var user = new User { Name = name, NameKey = User.NormalizeName(name), Role = UserRole.User, CreatedAt = ScanHarness.Start };
        db.Users.Add(user);
        if (library is { } id)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user.Id, LibraryId = id });
        return user.Id;
    }

    /// <summary>The notifier runs after the scan's commit on its own task: wait until it wrote <paramref name="count"/> rows.</summary>
    private static async Task WaitForRowsAsync(ScanHarness h, int count)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            await using var db = await h.ContextAsync();
            var rows = await db.UserNotifications.AsNoTracking().ToListAsync(Ct);
            if (rows.Count >= count)
                return;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Only {rows.Count} notifications after 30 s");
            await Task.Delay(20, Ct);
        }
    }
}
