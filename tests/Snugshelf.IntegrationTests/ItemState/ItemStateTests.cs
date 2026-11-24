using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.ItemState;

/// <summary>
/// <c>PUT /items/{id}/state</c> (Plan <c>m2-state</c>, D28 „Manual“, D31): Übergänge gesehen/ungesehen samt Events,
/// Rücknahme nur des letzten <c>Manual</c>-Events, Serie über alle sichtbaren Episoden, Grenze 5.000, Sichtbarkeit,
/// gleichzeitige erste Aufrufe, Löschen eines Users. Auf beiden Providern.
/// </summary>
public sealed class ItemStateTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static async Task<Guid> UserWithAccessAsync(ItemHost host, Guid libraryId, object? restrictions = null)
    {
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { libraryId } })).StatusCode);
        if (restrictions is not null)
            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{user}", restrictions)).StatusCode);
        return user;
    }

    private static async Task<(Guid Library, Item Movie)> MovieAsync(ItemHost host)
    {
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var movie = await host.AddItemAsync(library.Id, ItemKind.Movie, "Film", file: Path.Combine(folder, "a.mkv"));
        return (library.Id, movie);
    }

    private static Task<HttpResponseMessage> PutAsync(ItemHost host, Guid itemId, Guid userId, object patch) =>
        host.SendAsync(HttpMethod.Put, $"/items/{itemId}/state", patch, userId);

    private static async Task<UserStateView> SetAsync(ItemHost host, Guid itemId, Guid userId, object patch) =>
        await host.ReadAsync<UserStateView>(await PutAsync(host, itemId, userId, patch));

    private static async Task<List<PlayEvent>> EventsAsync(ItemHost host, Guid userId)
    {
        await using var db = await host.ContextAsync();
        return await db.PlayEvents.AsNoTracking().Where(e => e.UserId == userId).OrderBy(e => e.PlayedAt).ToListAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Watched_adds_one_manual_event_and_unwatched_removes_only_the_last_manual_one(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, movie) = await MovieAsync(host);
        var user = await UserWithAccessAsync(host, library);
        // Vorher: zwei manuelle Markierungen und eine Wiedergabe (M3), Zeile gesehen.
        await using (var db = await host.ContextAsync())
        {
            db.PlayEvents.AddRange(
                new PlayEvent { UserId = user, ItemId = movie.Id, PlayedAt = T0, Origin = PlayOrigin.Manual },
                new PlayEvent { UserId = user, ItemId = movie.Id, PlayedAt = T0.AddDays(1), Origin = PlayOrigin.Session },
                new PlayEvent { UserId = user, ItemId = movie.Id, PlayedAt = T0.AddDays(2), Origin = PlayOrigin.Manual });
            db.UserItemStates.Add(new UserItemState { UserId = user, ItemId = movie.Id, Watched = true, PlayCount = 3, PositionTicks = 99 });
            await db.SaveChangesAsync(Ct);
        }
        var bus = host.Host.Services.GetRequiredService<IEventBus>();
        var received = new List<ItemStateChangedEvent>();
        using var subscription = bus.Subscribe<ItemStateChangedEvent>(e =>
        {
            lock (received)
                received.Add(e);
        });

        var unwatched = await SetAsync(host, movie.Id, user, new { watched = false });
        Assert.False(unwatched.Watched);
        Assert.Equal(2, unwatched.PlayCount);
        Assert.Equal(T0.AddDays(1), unwatched.LastPlayedAt);
        var left = await EventsAsync(host, user);
        Assert.Equal([PlayOrigin.Manual, PlayOrigin.Session], left.Select(e => e.Origin));
        Assert.Equal(T0, left[0].PlayedAt);
        var changed = Assert.Single(received);
        Assert.Equal(user, changed.UserId);
        Assert.Equal([movie.Id], changed.ItemIds);

        // Ein zweites watched=false ändert nichts mehr (kein weiteres Event gelöscht, kein Client-Event).
        received.Clear();
        Assert.Equal(2, (await SetAsync(host, movie.Id, user, new { watched = false })).PlayCount);
        Assert.Equal(2, (await EventsAsync(host, user)).Count);
        Assert.Empty(received);

        var watched = await SetAsync(host, movie.Id, user, new { watched = true });
        Assert.True(watched.Watched);
        Assert.Equal(3, watched.PlayCount);
        Assert.Equal(0, watched.PositionTicks);
        Assert.Single(received);
        Assert.Equal(3, (await SetAsync(host, movie.Id, user, new { watched = true })).PlayCount);
        var events = await EventsAsync(host, user);
        Assert.Equal(3, events.Count);
        Assert.Equal(2, events.Count(e => e.Origin == PlayOrigin.Manual));
        await using (var db = await host.ContextAsync())
        {
            var row = await db.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == user, Ct);
            Assert.Equal(events.Count, row.PlayCount);
            Assert.NotNull(row.WatchedChangedAt);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Favorite_and_rating_are_set_cleared_and_validated(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, movie) = await MovieAsync(host);
        var user = await UserWithAccessAsync(host, library);

        var state = await SetAsync(host, movie.Id, user, new { favorite = true, rating = 80 });
        Assert.True(state.Favorite);
        Assert.Equal(80, state.Rating);
        Assert.False(state.Watched);
        Assert.Empty(await EventsAsync(host, user));

        // null = unverändert.
        state = await SetAsync(host, movie.Id, user, new { clearRating = true });
        Assert.True(state.Favorite);
        Assert.Null(state.Rating);
        state = await SetAsync(host, movie.Id, user, new { favorite = false, rating = 0 });
        Assert.False(state.Favorite);
        Assert.Equal(0, state.Rating);

        foreach (var bad in new object[] { new { rating = 101 }, new { rating = -1 }, new { rating = 40, clearRating = true } })
        {
            var response = await PutAsync(host, movie.Id, user, bad);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(UserStateErrors.Invalid, await ItemHost.CodeAsync(response));
        }
        Assert.Equal(0, (await SetAsync(host, movie.Id, user, new { })).Rating);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Show_and_season_apply_watched_to_visible_episodes_only(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var show = await host.AddItemAsync(library.Id, ItemKind.Show, "Dark");
        var s1 = await host.AddItemAsync(library.Id, ItemKind.Season, "Staffel 1", show.Id, index: 1);
        var s2 = await host.AddItemAsync(library.Id, ItemKind.Season, "Staffel 2", show.Id, index: 2);
        var e1 = await host.AddItemAsync(library.Id, ItemKind.Episode, "E1", s1.Id, Path.Combine(folder, "e1.mkv"), 1);
        var e2 = await host.AddItemAsync(library.Id, ItemKind.Episode, "E2", s1.Id, Path.Combine(folder, "e2.mkv"), 2);
        var e3 = await host.AddItemAsync(library.Id, ItemKind.Episode, "E3", s2.Id, Path.Combine(folder, "e3.mkv"), 1);
        var adult = await host.AddItemAsync(library.Id, ItemKind.Episode, "E4", s2.Id, Path.Combine(folder, "e4.mkv"), 2);
        // Freigabe 12 für alles, eine Episode 16: unsichtbar für MaxAge 12.
        await using (var db = await host.ContextAsync())
        {
            await db.Items.Where(i => i.LibraryId == library.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.EffectiveAgeRating, 12), Ct);
            await db.Items.Where(i => i.Id == adult.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.EffectiveAgeRating, 16), Ct);
        }
        host.Host.Services.GetRequiredService<Snugshelf.Core.Items.IItemVisibilityCache>().InvalidateAll();
        var kid = await UserWithAccessAsync(host, library.Id, new { maxAge = 12 });
        var bus = host.Host.Services.GetRequiredService<IEventBus>();
        var received = new List<ItemStateChangedEvent>();
        using var subscription = bus.Subscribe<ItemStateChangedEvent>(e =>
        {
            lock (received)
                received.Add(e);
        });

        var state = await SetAsync(host, show.Id, kid, new { watched = true, favorite = true });
        Assert.Equal(0, state.UnwatchedCount);
        Assert.True(state.Favorite);
        Assert.False(state.Watched);
        var events = await EventsAsync(host, kid);
        Assert.Equal(new[] { e1.Id, e2.Id, e3.Id }.Order(), events.Select(e => e.ItemId!.Value).Order());
        Assert.All(events, e => Assert.Equal(PlayOrigin.Manual, e.Origin));
        Assert.Equal(new[] { show.Id, s1.Id, s2.Id, e1.Id, e2.Id, e3.Id }.Order(), Assert.Single(received).ItemIds.Order());
        await using (var db = await host.ContextAsync())
        {
            Assert.False(await db.UserItemStates.AnyAsync(s => s.ItemId == adult.Id, Ct));
            Assert.True(await db.UserItemStates.Where(s => s.ItemId == e1.Id).Select(s => s.Watched).SingleAsync(Ct));
        }

        // Wiederholung: kein zweites Event. Staffel 1 ungesehen: nur ihre Episoden.
        Assert.Equal(0, (await SetAsync(host, show.Id, kid, new { watched = true })).UnwatchedCount);
        Assert.Equal(3, (await EventsAsync(host, kid)).Count);
        Assert.Equal(2, (await SetAsync(host, s1.Id, kid, new { watched = false })).UnwatchedCount);
        Assert.Equal([e3.Id], (await EventsAsync(host, kid)).Select(e => e.ItemId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invisible_items_answer_404_also_after_access_was_revoked(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, movie) = await MovieAsync(host);
        var stranger = await host.AddUserAsync();
        var response = await PutAsync(host, movie.Id, stranger, new { watched = true });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("item.not_found", await ItemHost.CodeAsync(response));
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(host, Guid.CreateVersion7(), stranger, new { favorite = true })).StatusCode);

        var user = await UserWithAccessAsync(host, library);
        Assert.True((await SetAsync(host, movie.Id, user, new { favorite = true })).Favorite);
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = Array.Empty<Guid>() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(host, movie.Id, user, new { favorite = false })).StatusCode);
        Assert.Empty(await EventsAsync(host, stranger));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Concurrent_first_calls_succeed_with_one_row_and_one_event(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, movie) = await MovieAsync(host);
        for (var round = 0; round < 3; round++)
        {
            var user = await UserWithAccessAsync(host, library);
            var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(i =>
                PutAsync(host, movie.Id, user, i % 2 == 0 ? new { watched = true } : new { favorite = true, watched = true })));
            Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
            await using var db = await host.ContextAsync();
            var row = await db.UserItemStates.AsNoTracking().SingleAsync(s => s.UserId == user, Ct);
            Assert.True(row.Watched);
            Assert.True(row.Favorite);
            Assert.Equal(1, row.PlayCount);
            Assert.Single(await EventsAsync(host, user));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Season_with_more_than_5000_episodes_is_rejected_and_5000_are_written_in_one_call(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(library.Id, ItemKind.Show, "Lang");
        var season = await host.AddItemAsync(library.Id, ItemKind.Season, "Staffel 1", show.Id, index: 1);
        var now = DateTimeOffset.UtcNow;
        await using (var db = await host.ContextAsync())
        {
            for (var i = 1; i <= UserItemStateService.MaxEpisodes + 1; i++)
            {
                db.Items.Add(new Item
                {
                    LibraryId = library.Id, ParentId = season.Id, Kind = ItemKind.Episode, Title = $"E{i}", SortTitle = $"E{i}", IndexNumber = i,
                    AddedAt = now, CreatedAt = now, UpdatedAt = now,
                });
            }
            await db.SaveChangesAsync(Ct);
        }
        var user = await UserWithAccessAsync(host, library.Id);

        var response = await PutAsync(host, season.Id, user, new { watched = true });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(UserStateErrors.TooLarge, await ItemHost.CodeAsync(response));
        Assert.Empty(await EventsAsync(host, user));

        await using (var db = await host.ContextAsync())
            await db.Items.Where(i => i.ParentId == season.Id && i.IndexNumber == 1).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, now), Ct);
        var watch = Stopwatch.StartNew();
        var state = await SetAsync(host, season.Id, user, new { watched = true });
        watch.Stop();
        var unwatch = Stopwatch.StartNew();
        await SetAsync(host, show.Id, user, new { watched = false });
        unwatch.Stop();
        TestContext.Current.TestOutputHelper?.WriteLine($"{kind}: 5000 episodes watched in {watch.ElapsedMilliseconds} ms, unwatched in {unwatch.ElapsedMilliseconds} ms");
        Assert.Equal(0, state.UnwatchedCount);
        Assert.Empty(await EventsAsync(host, user));
        // Ziel ≤ 1 s unter SQLite (Plan m2-state), hier mit Luft für langsame CI-Runner.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.ElapsedMilliseconds} ms");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_anonymizes_or_purges_events_from_this_endpoint(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (library, movie) = await MovieAsync(host);
        var keep = await UserWithAccessAsync(host, library);
        var purge = await UserWithAccessAsync(host, library);
        Assert.Equal(1, (await SetAsync(host, movie.Id, keep, new { watched = true })).PlayCount);
        Assert.Equal(1, (await SetAsync(host, movie.Id, purge, new { watched = true, favorite = true })).PlayCount);

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{keep}?purgeHistory=false")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{purge}?purgeHistory=true")).StatusCode);

        await using var db = await host.ContextAsync();
        Assert.False(await db.UserItemStates.AnyAsync(Ct));
        var events = await db.PlayEvents.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(SystemUsers.DeletedId, Assert.Single(events).UserId);
        Assert.Equal(PlayOrigin.Manual, events[0].Origin);
    }
}
