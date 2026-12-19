using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.History;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.History;

/// <summary>
/// Historie und Benutzerstatus (M2 Welle 0a): harte Löschung und <c>library-delete</c> ohne FK-Fehler, Zusammenführen mit
/// Zeilen auf beiden Seiten (Review <c>2026-11-21-m2-plans</c> M-2), Löschen eines Users (D37), Neuaufbau von
/// <c>PlayCount</c> (D31). Auf beiden Providern.
/// </summary>
public sealed class HistoryTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static async Task<(Guid LibraryId, string Folder)> LibraryAsync(ItemHost host)
    {
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        return (library.Id, folder);
    }

    private static async Task AddHistoryAsync(ItemHost host, Guid userId, Guid itemId, int events, Action<UserItemState>? state = null)
    {
        await using var db = await host.ContextAsync();
        for (var i = 0; i < events; i++)
            db.PlayEvents.Add(new PlayEvent { UserId = userId, ItemId = itemId, PlayedAt = T0.AddDays(i), Origin = PlayOrigin.Manual });
        var row = new UserItemState { UserId = userId, ItemId = itemId, PlayCount = events, Watched = events > 0 };
        state?.Invoke(row);
        db.UserItemStates.Add(row);
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_removes_history_rows_without_fk_errors(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (libraryId, folder) = await LibraryAsync(host);
        var user = await host.AddUserAsync();
        var movie = await host.AddItemAsync(libraryId, VideoKinds.Movie, "Gone", file: Path.Combine(folder, "gone.mkv"), removedAt: T0);
        await AddHistoryAsync(host, user, movie.Id, 2);

        var result = await host.Host.Services.GetRequiredService<IItemPurger>().PurgeItemAsync(movie.Id, host.AdminId, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.Equal(2, result.Counters["history.playEvents"]);
        Assert.Equal(1, result.Counters["history.userItemStates"]);
        await using var db = await host.ContextAsync();
        Assert.False(await db.PlayEvents.AnyAsync(Ct));
        Assert.False(await db.UserItemStates.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_removes_history_rows_in_batches(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (libraryId, folder) = await LibraryAsync(host);
        var user = await host.AddUserAsync();
        var show = await host.AddItemAsync(libraryId, VideoKinds.Show, "Show");
        var season = await host.AddItemAsync(libraryId, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var episode = await host.AddItemAsync(libraryId, VideoKinds.Episode, "Pilot", season.Id, Path.Combine(folder, "pilot.mkv"), 1);
        await AddHistoryAsync(host, user, episode.Id, 1);
        await AddHistoryAsync(host, user, show.Id, 0, s => s.Favorite = true);
        await using (var db = await host.ContextAsync())
            await db.Libraries.Where(l => l.Id == libraryId).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, T0), Ct);

        var result = await host.Host.Services.GetRequiredService<IItemPurger>().DeleteLibraryAsync(libraryId, _ => { }, Ct);

        Assert.True(result.Succeeded, result.Refusal?.Code);
        await using var check = await host.ContextAsync();
        Assert.False(await check.Libraries.AnyAsync(l => l.Id == libraryId, Ct));
        Assert.False(await check.PlayEvents.AnyAsync(Ct));
        Assert.False(await check.UserItemStates.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_moves_events_and_combines_state_rows(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (libraryId, folder) = await LibraryAsync(host);
        var both = await host.AddUserAsync();
        var onlySource = await host.AddUserAsync();
        var target = await host.AddItemAsync(libraryId, VideoKinds.Movie, "Film", file: Path.Combine(folder, "a.mkv"));
        var source = await host.AddItemAsync(libraryId, VideoKinds.Movie, "Film", file: Path.Combine(folder, "b.mkv"));
        // Ziel: ungesehen markiert (späterer Wechsel), Bewertung 80. Quelle: gesehen, Favorit, spätere Position.
        await AddHistoryAsync(host, both, target.Id, 0, s =>
        {
            s.Rating = 80;
            s.WatchlistAddedAt = T0.AddDays(3);
            s.WatchedChangedAt = T0.AddDays(10);
            s.LastPlayedAt = T0;
            s.PositionTicks = 1;
        });
        await AddHistoryAsync(host, both, source.Id, 2, s =>
        {
            s.Favorite = true;
            s.Rating = 20;
            s.WatchlistAddedAt = T0.AddDays(1);
            s.WatchedChangedAt = T0.AddDays(5);
            s.LastResumedAt = T0.AddDays(20);
            s.LastPlayedAt = T0.AddDays(20);
            s.PositionTicks = 99;
        });
        await AddHistoryAsync(host, onlySource, source.Id, 1, s => s.WatchlistAddedAt = T0.AddDays(7));

        var participants = host.Host.Services.GetServices<IItemMergeParticipant>().ToList();
        Assert.Contains(participants, p => p.Module == "history");
        var merge = new ItemMerge(libraryId, [new ItemMergePair(source.Id, target.Id)], []);
        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
            {
                Assert.Null(await participant.CheckAsync(db, merge, Ct));
                await participant.ApplyAsync(db, merge, Ct);
            }
            await db.SaveChangesAsync(Ct);
            await db.Items.Where(i => i.Id == source.Id).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        Assert.Equal(3, await check.PlayEvents.CountAsync(e => e.ItemId == target.Id, Ct));
        var combined = await check.UserItemStates.SingleAsync(s => s.UserId == both && s.ItemId == target.Id, Ct);
        Assert.True(combined.Favorite);
        Assert.Equal(80, combined.Rating);
        Assert.Equal(T0.AddDays(1), combined.WatchlistAddedAt);
        Assert.False(combined.Watched);
        Assert.Equal(T0.AddDays(10), combined.WatchedChangedAt);
        Assert.Equal(99, combined.PositionTicks);
        Assert.Equal(2, combined.PlayCount);
        Assert.Equal(T0.AddDays(20), combined.LastPlayedAt);
        var moved = await check.UserItemStates.SingleAsync(s => s.UserId == onlySource, Ct);
        Assert.Equal(target.Id, moved.ItemId);
        Assert.Equal(T0.AddDays(7), moved.WatchlistAddedAt);
        Assert.Equal(1, moved.PlayCount);
        Assert.Equal(T0, moved.LastPlayedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rebuild_counts_events_and_keeps_resume_time(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (libraryId, folder) = await LibraryAsync(host);
        var user = await host.AddUserAsync();
        var movie = await host.AddItemAsync(libraryId, VideoKinds.Movie, "Film", file: Path.Combine(folder, "a.mkv"));
        var other = await host.AddItemAsync(libraryId, VideoKinds.Movie, "Other", file: Path.Combine(folder, "b.mkv"));
        await AddHistoryAsync(host, user, movie.Id, 3, s =>
        {
            s.PlayCount = 7;
            s.LastResumedAt = T0.AddDays(30);
        });
        await using (var db = await host.ContextAsync())
        {
            db.PlayEvents.Add(new PlayEvent { UserId = user, ItemId = other.Id, PlayedAt = T0, Origin = PlayOrigin.Manual });
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = await host.ContextAsync())
        {
            await host.Host.Services.GetRequiredService<IPlayCountRebuilder>().RebuildAsync(db, null, [movie.Id, other.Id], Ct);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        var state = await check.UserItemStates.SingleAsync(s => s.ItemId == movie.Id, Ct);
        Assert.Equal(3, state.PlayCount);
        Assert.Equal(T0.AddDays(30), state.LastPlayedAt);
        var created = await check.UserItemStates.SingleAsync(s => s.ItemId == other.Id, Ct);
        Assert.Equal(1, created.PlayCount);
        Assert.Equal(T0, created.LastPlayedAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_anonymizes_or_purges_history(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (libraryId, folder) = await LibraryAsync(host);
        var movie = await host.AddItemAsync(libraryId, VideoKinds.Movie, "Film", file: Path.Combine(folder, "a.mkv"));
        var keep = await host.AddUserAsync();
        var purge = await host.AddUserAsync();
        await AddHistoryAsync(host, keep, movie.Id, 2);
        await AddHistoryAsync(host, purge, movie.Id, 1);

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{keep}?purgeHistory=false")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{purge}?purgeHistory=true")).StatusCode);

        await using var db = await host.ContextAsync();
        Assert.False(await db.UserItemStates.AnyAsync(Ct));
        var events = await db.PlayEvents.ToListAsync(Ct);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(SystemUsers.DeletedId, e.UserId));
    }
}
