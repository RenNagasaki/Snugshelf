using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Streaming.Progress;
using static Snugshelf.IntegrationTests.Playback.Progress.ProgressKit;

namespace Snugshelf.IntegrationTests.Playback.Progress;

/// <summary>Hubs „Weiterschauen“ und „Nächste Folge“ über <c>GET /home</c> (Plan <c>m3-progress</c>, M-1), beide Provider.</summary>
public sealed class HubTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Continue_watching_orders_by_last_play_drops_watched_keeps_rewatched_and_hides_invisible(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var movie = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var show = await PlaybackHarness.AddShowAsync(host, admin, [2], Ct);
        var adult = await PlaybackHarness.AddShowAsync(host, admin, [1], Ct, title: "Erwachsen", libraryId: show.LibraryId);
        await using (var db = await host.DbAsync(Ct))
        {
            var ids = adult.Episodes.Select(e => e.ItemId).Concat(adult.SeasonIds).Append(adult.ShowId).ToList();
            await db.Items.Where(i => ids.Contains(i.Id)).ExecuteUpdateAsync(u => u.SetProperty(i => i.EffectiveAgeRating, 18), Ct);
            // Ohne Freigabe verbirgt MaxAge ein Item (UnratedPolicy): die übrige Serie bekommt 6.
            await db.Items.Where(i => i.LibraryId == show.LibraryId && !ids.Contains(i.Id)).ExecuteUpdateAsync(u => u.SetProperty(i => i.EffectiveAgeRating, 6), Ct);
        }
        var (userId, user) = await PlaybackHarness.AddUserAsync(host, admin, "viewer", [show.LibraryId], Ct, maxAge: 12);
        var first = show.Episodes[0].ItemId;
        var second = show.Episodes[1].ItemId;

        var decided = await PlaybackHarness.DecideAsync(host, user, first, Ct);
        await PlaybackHarness.ProgressOkAsync(host, user, decided.SessionId, Minutes(5), paused: false, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        decided = await PlaybackHarness.DecideAsync(host, user, second, Ct);
        await PlaybackHarness.ProgressOkAsync(host, user, decided.SessionId, Minutes(5), paused: false, Ct);
        // Neuer, aber unsichtbar: Film ohne Bibliothekszugriff, Folge über der Altersgrenze.
        await using (var db = await host.DbAsync(Ct))
        {
            var newest = host.Clock.GetUtcNow().AddMinutes(5);
            db.UserItemStates.AddRange(
                new UserItemState { UserId = userId, ItemId = movie.ItemId, PositionTicks = Minutes(10), LastPlayedAt = newest },
                new UserItemState { UserId = userId, ItemId = adult.Episodes[0].ItemId, PositionTicks = Minutes(10), LastPlayedAt = newest });
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal([second, first], await HubAsync(host, user, ContinueWatchingHub.Key, Ct));

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await PlaybackHarness.ProgressOkAsync(host, user, decided.SessionId, Minutes(44), paused: false, Ct);
        Assert.Equal([first], await HubAsync(host, user, ContinueWatchingHub.Key, Ct));

        // Erneut angespielt: gesehen und mit Position, steht wieder vorn (wie Plex).
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        decided = await PlaybackHarness.DecideAsync(host, user, second, Ct);
        await PlaybackHarness.ProgressOkAsync(host, user, decided.SessionId, Minutes(3), paused: false, Ct);
        Assert.True((await StateAsync(host, userId, second, Ct))!.Watched);
        Assert.Equal([second, first], await HubAsync(host, user, ContinueWatchingHub.Key, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Next_up_follows_the_last_watched_episode_per_show(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var crossing = await PlaybackHarness.AddShowAsync(host, admin, [2, 2], Ct, title: "Wechsel");
        var library = crossing.LibraryId;
        var specials = await PlaybackHarness.AddShowAsync(host, admin, [2], Ct, title: "Specials", libraryId: library);
        var missing = await PlaybackHarness.AddShowAsync(host, admin, [3], Ct, title: "Fehlt", libraryId: library);
        var finished = await PlaybackHarness.AddShowAsync(host, admin, [2], Ct, title: "Ende", libraryId: library);
        var season = await PlaybackHarness.AddShowAsync(host, admin, [2, 1], Ct, title: "Staffel", libraryId: library);
        var continuing = await PlaybackHarness.AddShowAsync(host, admin, [3], Ct, title: "Weiter", libraryId: library);
        var special = await AddSpecialAsync(host, specials);
        await using (var db = await host.DbAsync(Ct))
        {
            var version = missing.Episodes[1].VersionId;
            await db.MediaFiles.Where(f => f.MediaVersionId == version).ExecuteUpdateAsync(u => u.SetProperty(f => f.MissingSince, host.Clock.GetUtcNow()), Ct);
        }

        async Task WatchAsync(Guid itemId)
        {
            host.Clock.Advance(TimeSpan.FromMinutes(1));
            await SetStateAsync(host, admin, itemId, new { watched = true }, Ct);
        }

        await WatchAsync(crossing.Episodes[1].ItemId);
        await WatchAsync(special);
        await WatchAsync(missing.Episodes[0].ItemId);
        await WatchAsync(finished.Episodes[1].ItemId);
        await WatchAsync(season.SeasonIds[0]);
        await WatchAsync(continuing.Episodes[0].ItemId);
        var decided = await PlaybackHarness.DecideAsync(host, admin, continuing.Episodes[1].ItemId, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(5), paused: false, Ct);

        Assert.Equal([continuing.Episodes[1].ItemId], await HubAsync(host, admin, ContinueWatchingHub.Key, Ct));
        // Neueste Serie zuerst; Specials, die zu Ende gesehene Serie und die in „Weiterschauen“ fehlen.
        Assert.Equal(
            [season.Episodes.Single(e => e.Season == 2).ItemId, missing.Episodes[2].ItemId, crossing.Episodes[2].ItemId],
            await HubAsync(host, admin, NextUpHub.Key, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task With_a_library_both_hubs_keep_only_its_items(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var first = await PlaybackHarness.AddShowAsync(host, admin, [3], Ct, title: "Erste");
        var second = await PlaybackHarness.AddShowAsync(host, admin, [3], Ct, title: "Zweite");
        var movie = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        Guid movieLibrary;
        await using (var db = await host.DbAsync(Ct))
            movieLibrary = await db.Items.Where(i => i.Id == movie.ItemId).Select(i => i.LibraryId).SingleAsync(Ct);
        Assert.NotEqual(first.LibraryId, second.LibraryId);

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await SetStateAsync(host, admin, first.Episodes[0].ItemId, new { watched = true }, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await SetStateAsync(host, admin, second.Episodes[0].ItemId, new { watched = true }, Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, movie.ItemId, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, Minutes(5), paused: false, Ct);

        Assert.Equal([movie.ItemId], await HubAsync(host, admin, ContinueWatchingHub.Key, Ct));
        Assert.Equal([second.Episodes[1].ItemId, first.Episodes[1].ItemId], await HubAsync(host, admin, NextUpHub.Key, Ct));

        Assert.Empty(await LibraryHubAsync(host, admin, first.LibraryId, ContinueWatchingHub.Key));
        Assert.Equal([first.Episodes[1].ItemId], await LibraryHubAsync(host, admin, first.LibraryId, NextUpHub.Key));
        Assert.Equal([second.Episodes[1].ItemId], await LibraryHubAsync(host, admin, second.LibraryId, NextUpHub.Key));
        Assert.Equal([movie.ItemId], await LibraryHubAsync(host, admin, movieLibrary, ContinueWatchingHub.Key));
        Assert.Empty(await LibraryHubAsync(host, admin, movieLibrary, NextUpHub.Key));
    }

    private static async Task<List<Guid>> LibraryHubAsync(Auth.AuthHost host, Snugshelf.Server.Auth.AuthTokens tokens, Guid libraryId, string key)
    {
        using var response = await host.SendAsync(HttpMethod.Get, $"/api/v1/home?libraryId={libraryId}", tokens.AccessToken, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var home = (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<ProgressKit.Home>(response.Content, PlaybackHarness.Json, Ct))!;
        return [.. home.Hubs.Where(h => h.Key == key).SelectMany(h => h.Items).Select(c => c.Id)];
    }

    /// <summary>Staffel 0 mit einer abspielbaren Folge unter der Serie.</summary>
    private static async Task<Guid> AddSpecialAsync(Auth.AuthHost host, PlaybackShow show)
    {
        var now = host.Clock.GetUtcNow();
        await using var db = await host.DbAsync(Ct);
        var folder = await db.LibraryFolders.Where(f => f.LibraryId == show.LibraryId).Select(f => f.Path).FirstAsync(Ct);
        Item New(ItemKind kind, string title, Guid parent, int index) => new()
        {
            LibraryId = show.LibraryId, Kind = kind, Title = title, SortTitle = title, ParentId = parent, IndexNumber = index,
            AddedAt = now, CreatedAt = now, UpdatedAt = now,
        };
        var season = New(VideoKinds.Season, "Specials", show.ShowId, 0);
        var episode = New(VideoKinds.Episode, "Special 1", season.Id, 1);
        var version = new MediaVersion { ItemId = episode.Id, Container = "mkv", Runtime = TimeSpan.FromMinutes(45) };
        db.AddRange(season, episode, version,
            new MediaFile { MediaVersionId = version.Id, Path = Path.Combine(folder, $"{show.ShowId:N}-s0e1.mkv"), MTime = now, Size = 1 });
        await db.SaveChangesAsync(Ct);
        return episode.Id;
    }
}
