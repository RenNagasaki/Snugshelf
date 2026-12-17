using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Daten der Wiedergabe (M3 Welle 0a, D80): eine offene Session je Device, ein Session-Event je Session, harte Löschung
/// und <c>library-delete</c> mit offener Session, Zusammenführen mit Zeilen auf beiden Seiten, Löschen eines Users mit
/// offener Session und die Aufbewahrung samt <c>devices</c> und <c>media-version-tombstones</c>. Auf beiden Providern.
/// </summary>
public sealed class PlaybackDataTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed record Fixture(ItemHost Host, Guid LibraryId, string Folder, Guid UserId, Guid DeviceId);

    private static async Task<Fixture> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var user = await host.AddUserAsync();
        var device = await AddDeviceAsync(host, user, T0);
        return new Fixture(host, library.Id, folder, user, device);
    }

    private static async Task<Guid> AddDeviceAsync(ItemHost host, Guid userId, DateTimeOffset lastSeen)
    {
        await using var db = await host.ContextAsync();
        var device = new Device { UserId = userId, Name = "Browser", Platform = "web", CreatedAt = lastSeen, LastSeenAt = lastSeen };
        db.Devices.Add(device);
        await db.SaveChangesAsync(Ct);
        return device.Id;
    }

    private static async Task<Guid> VersionAsync(ItemHost host, Guid itemId)
    {
        await using var db = await host.ContextAsync();
        return await db.MediaVersions.Where(v => v.ItemId == itemId).Select(v => v.Id).SingleAsync(Ct);
    }

    private static PlaybackSession Session(Fixture f, Guid itemId, Guid versionId, DateTimeOffset? endedAt = null, Guid? deviceId = null) => new()
    {
        UserId = f.UserId,
        DeviceId = deviceId ?? f.DeviceId,
        ItemId = itemId,
        MediaVersionId = versionId,
        Mode = PlaybackMode.DirectPlay,
        StartedAt = T0,
        LastStreamedAt = T0,
        EndedAt = endedAt,
        EndReason = endedAt is null ? null : SessionEndReason.Stopped,
    };

    private static async Task<PlaybackSession> AddSessionAsync(Fixture f, Guid itemId, DateTimeOffset? endedAt = null, bool withEvent = false)
    {
        var session = Session(f, itemId, await VersionAsync(f.Host, itemId), endedAt);
        await using var db = await f.Host.ContextAsync();
        db.PlaybackSessions.Add(session);
        if (withEvent)
        {
            db.PlayEvents.Add(new PlayEvent
            {
                UserId = f.UserId, ItemId = itemId, PlayedAt = T0, Origin = PlayOrigin.Session, PlaybackSessionId = session.Id,
            });
        }
        await db.SaveChangesAsync(Ct);
        return session;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Second_open_session_of_a_device_fails_in_the_database(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        await AddSessionAsync(f, movie.Id, endedAt: T0);
        await AddSessionAsync(f, movie.Id);

        await using var db = await host.ContextAsync();
        db.PlaybackSessions.Add(Session(f, movie.Id, await VersionAsync(host, movie.Id)));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Second_event_of_a_session_fails_in_the_database(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        var session = await AddSessionAsync(f, movie.Id, endedAt: T0, withEvent: true);

        await using var db = await host.ContextAsync();
        db.PlayEvents.Add(new PlayEvent { UserId = f.UserId, ItemId = movie.Id, PlayedAt = T0, Origin = PlayOrigin.Session, PlaybackSessionId = session.Id });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_session_keeps_its_play_event(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        var session = await AddSessionAsync(f, movie.Id, endedAt: T0, withEvent: true);

        await using (var db = await host.ContextAsync())
            await db.PlaybackSessions.Where(s => s.Id == session.Id).ExecuteDeleteAsync(Ct);

        await using var check = await host.ContextAsync();
        var played = await check.PlayEvents.SingleAsync(Ct);
        Assert.Null(played.PlaybackSessionId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_refuses_an_open_session_and_removes_ended_ones(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var purger = host.Host.Services.GetRequiredService<IItemPurger>();
        var open = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Open", file: Path.Combine(f.Folder, "open.mkv"), removedAt: T0);
        var ended = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Ended", file: Path.Combine(f.Folder, "ended.mkv"), removedAt: T0);
        await AddSessionAsync(f, open.Id);
        await AddSessionAsync(f, ended.Id, endedAt: T0, withEvent: true);

        Assert.Equal(PlaybackDataErrors.ItemInUse, (await purger.CheckItemAsync(open.Id, Ct))?.Code);
        var refused = await purger.PurgeItemAsync(open.Id, host.AdminId, Ct);
        Assert.Equal(PlaybackDataErrors.ItemInUse, refused.Refusal?.Code);

        var result = await purger.PurgeItemAsync(ended.Id, host.AdminId, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.Equal(1, result.Counters["streaming.sessions"]);
        await using var db = await host.ContextAsync();
        Assert.False(await db.PlaybackSessions.AnyAsync(s => s.ItemId == ended.Id, Ct));
        Assert.True(await db.PlaybackSessions.AnyAsync(s => s.ItemId == open.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_route_refuses_an_open_session_but_the_job_revokes_it(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var purger = host.Host.Services.GetRequiredService<IItemPurger>();
        var show = await host.AddItemAsync(f.LibraryId, VideoKinds.Show, "Show");
        var season = await host.AddItemAsync(f.LibraryId, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var episode = await host.AddItemAsync(f.LibraryId, VideoKinds.Episode, "Pilot", season.Id, Path.Combine(f.Folder, "pilot.mkv"), 1);
        await AddSessionAsync(f, episode.Id, endedAt: T0, withEvent: true);
        var other = await AddDeviceAsync(host, f.UserId, T0);
        await using (var db = await host.ContextAsync())
        {
            db.PlaybackSessions.Add(Session(f, episode.Id, await VersionAsync(host, episode.Id), deviceId: other));
            db.UserShowPrefs.Add(new UserShowPrefs { UserId = f.UserId, ShowId = show.Id, AudioLang = "ger", SubtitleMode = SubtitleMode.Forced });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(PlaybackDataErrors.ItemInUse, (await purger.CheckLibraryAsync(f.LibraryId, Ct))?.Code);

        await using (var db = await host.ContextAsync())
            await db.Libraries.Where(l => l.Id == f.LibraryId).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, T0), Ct);
        var result = await purger.DeleteLibraryAsync(f.LibraryId, _ => { }, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.Equal(1, result.Counters["streaming.revokedSessions"]);
        await using var check = await host.ContextAsync();
        Assert.False(await check.Libraries.AnyAsync(l => l.Id == f.LibraryId, Ct));
        Assert.False(await check.PlaybackSessions.AnyAsync(Ct));
        Assert.False(await check.UserShowPrefs.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_moves_sessions_and_keeps_the_target_show_prefs(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var target = await host.AddItemAsync(f.LibraryId, VideoKinds.Show, "Show");
        var source = await host.AddItemAsync(f.LibraryId, VideoKinds.Show, "Show");
        var targetMovie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        var sourceMovie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "b.mkv"));
        var other = await host.AddUserAsync();
        await AddSessionAsync(f, targetMovie.Id, endedAt: T0);
        var open = await AddSessionAsync(f, sourceMovie.Id);
        await using (var db = await host.ContextAsync())
        {
            db.UserShowPrefs.AddRange(
                new UserShowPrefs { UserId = f.UserId, ShowId = target.Id, AudioLang = "eng" },
                new UserShowPrefs { UserId = f.UserId, ShowId = source.Id, AudioLang = "ger" },
                new UserShowPrefs { UserId = other, ShowId = source.Id, SubtitleMode = SubtitleMode.Always });
            await db.SaveChangesAsync(Ct);
        }

        var participants = host.Host.Services.GetServices<IItemMergeParticipant>().ToList();
        Assert.Contains(participants, p => p.Module == "streaming");
        var merge = new ItemMerge(f.LibraryId, [new ItemMergePair(source.Id, target.Id), new ItemMergePair(sourceMovie.Id, targetMovie.Id)], []);
        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
            {
                Assert.Null(await participant.CheckAsync(db, merge, Ct));
                await participant.ApplyAsync(db, merge, Ct);
            }
            await db.SaveChangesAsync(Ct);
            await db.MediaVersions.Where(v => v.ItemId == sourceMovie.Id).ExecuteUpdateAsync(u => u.SetProperty(v => v.ItemId, targetMovie.Id), Ct);
            await db.Items.Where(i => i.Id == source.Id || i.Id == sourceMovie.Id).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        var moved = await check.PlaybackSessions.SingleAsync(s => s.Id == open.Id, Ct);
        Assert.Equal(targetMovie.Id, moved.ItemId);
        Assert.Null(moved.EndedAt);
        Assert.Equal(2, await check.PlaybackSessions.CountAsync(s => s.ItemId == targetMovie.Id, Ct));
        Assert.Equal("eng", (await check.UserShowPrefs.SingleAsync(p => p.UserId == f.UserId, Ct)).AudioLang);
        var carried = await check.UserShowPrefs.SingleAsync(p => p.UserId == other, Ct);
        Assert.Equal(target.Id, carried.ShowId);
        Assert.Equal(SubtitleMode.Always, carried.SubtitleMode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_with_an_open_session_leaves_no_rows(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var show = await host.AddItemAsync(f.LibraryId, VideoKinds.Show, "Show");
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        await AddSessionAsync(f, movie.Id, endedAt: T0, withEvent: true);
        await using (var db = await host.ContextAsync())
        {
            db.PlaybackSessions.Add(Session(f, movie.Id, await VersionAsync(host, movie.Id)));
            db.UserShowPrefs.Add(new UserShowPrefs { UserId = f.UserId, ShowId = show.Id, AudioLang = "ger" });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{f.UserId}?purgeHistory=false")).StatusCode);

        await using var check = await host.ContextAsync();
        Assert.False(await check.PlaybackSessions.AnyAsync(Ct));
        Assert.False(await check.UserShowPrefs.AnyAsync(Ct));
        Assert.False(await check.Devices.AnyAsync(d => d.UserId == f.UserId, Ct));
        var played = await check.PlayEvents.SingleAsync(Ct);
        Assert.Equal(SystemUsers.DeletedId, played.UserId);
        Assert.Null(played.PlaybackSessionId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Retention_keeps_device_and_tombstone_until_the_session_expires(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var endedAt = T0.AddDays(400);
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        var version = await VersionAsync(host, movie.Id);
        await AddSessionAsync(f, movie.Id, endedAt: endedAt, withEvent: true);
        await using (var db = await host.ContextAsync())
            await db.MediaVersions.Where(v => v.Id == version).ExecuteUpdateAsync(u => u.SetProperty(v => v.RemovedAt, T0), Ct);
        var steps = host.Host.Services.GetServices<IHousekeepingStep>()
            .Where(s => s.Name is "playback-sessions" or "devices" or "media-version-tombstones").OrderBy(s => s.Order).ToList();
        Assert.Equal(new[] { "playback-sessions", "devices", "media-version-tombstones" }, steps.Select(s => s.Name));

        await RunAsync(endedAt.AddDays(89));
        await using (var db = await host.ContextAsync())
        {
            Assert.True(await db.PlaybackSessions.AnyAsync(Ct));
            Assert.True(await db.Devices.AnyAsync(d => d.Id == f.DeviceId, Ct));
            Assert.True(await db.MediaVersions.AnyAsync(v => v.Id == version, Ct));
        }

        await RunAsync(endedAt.AddDays(91));
        await using var check = await host.ContextAsync();
        Assert.False(await check.PlaybackSessions.AnyAsync(Ct));
        Assert.False(await check.Devices.AnyAsync(d => d.Id == f.DeviceId, Ct));
        Assert.False(await check.MediaVersions.AnyAsync(v => v.Id == version, Ct));
        Assert.Null((await check.PlayEvents.SingleAsync(Ct)).PlaybackSessionId);

        async Task RunAsync(DateTimeOffset now)
        {
            foreach (var step in steps)
            {
                HousekeepingStepResult result;
                do
                {
                    await using var db = await host.ContextAsync();
                    await using var transaction = await db.Database.BeginTransactionAsync(Ct);
                    result = await step.RunAsync(db, new HousekeepingContext(now), Ct);
                    await db.SaveChangesAsync(Ct);
                    await transaction.CommitAsync(Ct);
                }
                while (result.More);
            }
        }
    }
}
