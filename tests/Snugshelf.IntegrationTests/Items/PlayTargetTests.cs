using System.Net;
using System.Text.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Items;

/// <summary>
/// <c>GET /items/{id}/play-target</c> (D122): Film und Episode mit Datei sind ihr eigenes Ziel, Serie und Staffel die erste
/// ungesehene Folge mit Datei (Specials nur ohne andere Folgen, alles gesehen = die erste). Season, numbers, resume state,
/// position, runtime and the season a show opens, also in the 409 body. Auf beiden Providern.
/// </summary>
public sealed class PlayTargetTests(PostgresFixture postgres)
{
    private static Task<HttpResponseMessage> TargetAsync(ItemHost host, Guid itemId, Guid userId) =>
        host.SendAsync(HttpMethod.Get, $"/items/{itemId}/play-target", userId: userId);

    private static async Task<Guid> TargetIdAsync(ItemHost host, Guid itemId, Guid userId) =>
        (await host.ReadAsync<PlayTargetView>(await TargetAsync(host, itemId, userId))).ItemId;

    private static async Task<PlayTargetView> ViewAsync(ItemHost host, Guid itemId, Guid userId) =>
        await host.ReadAsync<PlayTargetView>(await TargetAsync(host, itemId, userId));

    private static async Task<Guid?> OpenSeasonOfConflictAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        Assert.Equal(PlayTargetRules.NothingToPlayCode, body.GetProperty("code").GetString());
        return body.TryGetProperty(PlayTargetRules.OpenSeasonIdExtension, out var open) ? open.GetGuid() : null;
    }

    private static async Task PlayedAsync(ItemHost host, Guid userId, Guid itemId, bool watched = false, DateTimeOffset? lastPlayedAt = null,
        long positionTicks = 0)
    {
        await using var db = await host.ContextAsync();
        db.UserItemStates.Add(new UserItemState
        {
            UserId = userId, ItemId = itemId, Watched = watched, LastPlayedAt = lastPlayedAt, PositionTicks = positionTicks,
            PlayCount = lastPlayedAt is null ? 0 : 1,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task RuntimeAsync(ItemHost host, TimeSpan runtime, params Guid[] itemIds)
    {
        await using var db = await host.ContextAsync();
        foreach (var item in db.Items.Where(i => itemIds.Contains(i.Id)))
            item.Runtime = runtime;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Movies_play_themselves_only_with_a_file(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var withFile = await host.AddItemAsync(library.Id, VideoKinds.Movie, "File", file: Path.Combine(folder, "a.mkv"));
        var withoutFile = await host.AddItemAsync(library.Id, VideoKinds.Movie, "No file");
        var invisible = await host.AddItemAsync(other.Id, VideoKinds.Movie, "Elsewhere", file: Path.Combine(host.Folder("other"), "b.mkv"));
        var user = await BrowseSeed.UserAsync(host, library.Id);

        Assert.Equal(withFile.Id, await TargetIdAsync(host, withFile.Id, user));
        var conflict = await TargetAsync(host, withoutFile.Id, user);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(PlayTargetRules.NothingToPlayCode, await ItemHost.CodeAsync(conflict));
        var hidden = await TargetAsync(host, invisible.Id, user);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(ItemErrors.NotFound, await ItemHost.CodeAsync(hidden));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Shows_and_seasons_play_the_first_unwatched_episode_with_a_file(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Show");
        var specials = await host.AddItemAsync(library.Id, VideoKinds.Season, "Specials", show.Id, index: 0);
        var s1 = await host.AddItemAsync(library.Id, VideoKinds.Season, "S1", show.Id, index: 1);
        var s2 = await host.AddItemAsync(library.Id, VideoKinds.Season, "S2", show.Id, index: 2);
        await host.AddItemAsync(library.Id, VideoKinds.Episode, "S0E1", specials.Id, Path.Combine(folder, "s0e1.mkv"), 1);
        var s1e1 = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S1E1", s1.Id, Path.Combine(folder, "s1e1.mkv"), 1);
        var s1e2 = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S1E2", s1.Id, Path.Combine(folder, "s1e2.mkv"), 2);
        await host.AddItemAsync(library.Id, VideoKinds.Episode, "S1E3 without file", s1.Id, index: 3);
        var s2e1 = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S2E1", s2.Id, Path.Combine(folder, "s2e1.mkv"), 1);
        var user = await BrowseSeed.UserAsync(host, library.Id);

        Assert.Equal(s1e1.Id, await TargetIdAsync(host, show.Id, user));
        await BrowseSeed.StateAsync(host, user, s1e1.Id, watched: true);
        Assert.Equal(s1e2.Id, await TargetIdAsync(host, show.Id, user));
        Assert.Equal(s1e2.Id, await TargetIdAsync(host, s1.Id, user));
        Assert.Equal(s2e1.Id, await TargetIdAsync(host, s2.Id, user));

        // S1E3 hat keine Datei, das Special zählt nicht: als Nächstes S2E1, danach wieder von vorn.
        await BrowseSeed.StateAsync(host, user, s1e2.Id, watched: true);
        Assert.Equal(s2e1.Id, await TargetIdAsync(host, show.Id, user));
        Assert.Equal(s1e1.Id, await TargetIdAsync(host, s1.Id, user));
        await BrowseSeed.StateAsync(host, user, s2e1.Id, watched: true);
        Assert.Equal(s1e1.Id, await TargetIdAsync(host, show.Id, user));

        // Fremder Gesehen-Stand zählt nicht.
        var other = await BrowseSeed.UserAsync(host, library.Id);
        Assert.Equal(s1e1.Id, await TargetIdAsync(host, show.Id, other));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Specials_play_when_there_is_nothing_else_and_empty_seasons_conflict(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Only specials");
        var specials = await host.AddItemAsync(library.Id, VideoKinds.Season, "Specials", show.Id, index: 0);
        var empty = await host.AddItemAsync(library.Id, VideoKinds.Season, "S1", show.Id, index: 1);
        await host.AddItemAsync(library.Id, VideoKinds.Episode, "Missing", empty.Id, index: 1);
        var special = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S0E1", specials.Id, Path.Combine(folder, "s0e1.mkv"), 1);
        var user = await BrowseSeed.UserAsync(host, library.Id);

        Assert.Equal(special.Id, await TargetIdAsync(host, show.Id, user));
        var conflict = await TargetAsync(host, empty.Id, user);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(PlayTargetRules.NothingToPlayCode, await ItemHost.CodeAsync(conflict));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_movie_resumes_at_its_position_until_it_is_watched(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var started = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Started", file: Path.Combine(folder, "a.mkv"));
        var finished = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Finished", file: Path.Combine(folder, "b.mkv"));
        var fresh = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Fresh", file: Path.Combine(folder, "c.mkv"));
        await RuntimeAsync(host, TimeSpan.FromSeconds(1200), started.Id, finished.Id, fresh.Id);
        var user = await BrowseSeed.UserAsync(host, library.Id);
        await PlayedAsync(host, user, started.Id, lastPlayedAt: DateTimeOffset.UtcNow, positionTicks: TimeSpan.FromSeconds(600).Ticks);
        await PlayedAsync(host, user, finished.Id, watched: true, lastPlayedAt: DateTimeOffset.UtcNow, positionTicks: TimeSpan.FromSeconds(600).Ticks);

        var resumed = await ViewAsync(host, started.Id, user);
        Assert.Equal(new PlayTargetView(started.Id, null, null, null, true, 6_000_000_000, 1200, null), resumed);
        Assert.Equal(0.5, PlayTargetRules.Progress(resumed));
        var watched = await ViewAsync(host, finished.Id, user);
        Assert.Equal(new PlayTargetView(finished.Id, null, null, null, false, 6_000_000_000, 1200, null), watched);
        Assert.Null(PlayTargetRules.Progress(watched));
        Assert.Equal(new PlayTargetView(fresh.Id, null, null, null, false, 0, 1200, null), await ViewAsync(host, fresh.Id, user));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_show_opens_the_last_played_season_else_the_target_season_and_describes_the_target(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Show");
        var specials = await host.AddItemAsync(library.Id, VideoKinds.Season, "Specials", show.Id, index: 0);
        var s1 = await host.AddItemAsync(library.Id, VideoKinds.Season, "S1", show.Id, index: 1);
        var s2 = await host.AddItemAsync(library.Id, VideoKinds.Season, "S2", show.Id, index: 2);
        await host.AddItemAsync(library.Id, VideoKinds.Episode, "S0E1", specials.Id, Path.Combine(folder, "s0e1.mkv"), 1);
        var s1e1 = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S1E1", s1.Id, Path.Combine(folder, "s1e1.mkv"), 1);
        var s1e2 = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S1E2", s1.Id, Path.Combine(folder, "s1e2.mkv"), 2);
        var s2e1 = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S2E1", s2.Id, Path.Combine(folder, "s2e1.mkv"), 1);
        var s2e2 = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S2E2", s2.Id, Path.Combine(folder, "s2e2.mkv"), 2);
        var s2e3 = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S2E3", s2.Id, Path.Combine(folder, "s2e3.mkv"), 3);
        await RuntimeAsync(host, TimeSpan.FromSeconds(1200), s2e1.Id, s2e3.Id);
        var user = await BrowseSeed.UserAsync(host, library.Id);
        var other = await BrowseSeed.UserAsync(host, library.Id);
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(new PlayTargetView(s1e1.Id, s1.Id, 1, 1, false, 0, null, s1.Id), await ViewAsync(host, show.Id, user));

        // Watched without a play time: S1 is done, nothing was played, the target's season S2 opens.
        await PlayedAsync(host, user, s1e1.Id, watched: true);
        await PlayedAsync(host, user, s1e2.Id, watched: true);
        Assert.Equal(new PlayTargetView(s2e1.Id, s2.Id, 2, 1, false, 0, 1200, s2.Id), await ViewAsync(host, show.Id, user));

        // Another user's play time does not count; the own one in S1 wins over the target's season.
        await PlayedAsync(host, other, s2e2.Id, lastPlayedAt: now);
        await using (var db = await host.ContextAsync())
        {
            var state = db.UserItemStates.Single(st => st.UserId == user && st.ItemId == s1e2.Id);
            state.LastPlayedAt = now.AddDays(-2);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        Assert.Equal(s1.Id, (await ViewAsync(host, show.Id, user)).OpenSeasonId);

        // S2E1 and S2E2 watched, S2E3 played last at 600 s of 1200 s.
        await PlayedAsync(host, user, s2e1.Id, watched: true, lastPlayedAt: now.AddDays(-1));
        await PlayedAsync(host, user, s2e2.Id, watched: true);
        await PlayedAsync(host, user, s2e3.Id, lastPlayedAt: now, positionTicks: TimeSpan.FromSeconds(600).Ticks);
        var target = await ViewAsync(host, show.Id, user);
        Assert.Equal(new PlayTargetView(s2e3.Id, s2.Id, 2, 3, true, 6_000_000_000, 1200, s2.Id), target);
        Assert.Equal(0.5, PlayTargetRules.Progress(target));
        Assert.Equal(new PlayTargetView(s2e3.Id, s2.Id, 2, 3, true, 6_000_000_000, 1200, null), await ViewAsync(host, s2.Id, user));
        Assert.Equal(new PlayTargetView(s2e3.Id, s2.Id, 2, 3, true, 6_000_000_000, 1200, null), await ViewAsync(host, s2e3.Id, user));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_show_with_only_specials_opens_season_0_and_nothing_playable_still_names_the_season(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("shows");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var onlySpecials = await host.AddItemAsync(library.Id, VideoKinds.Show, "Only specials");
        var specials = await host.AddItemAsync(library.Id, VideoKinds.Season, "Specials", onlySpecials.Id, index: 0);
        var special = await host.AddItemAsync(library.Id, VideoKinds.Episode, "S0E4", specials.Id, Path.Combine(folder, "s0e4.mkv"), 4);
        var missing = await host.AddItemAsync(library.Id, VideoKinds.Show, "Missing files");
        var missingSpecials = await host.AddItemAsync(library.Id, VideoKinds.Season, "Specials", missing.Id, index: 0);
        var missingS1 = await host.AddItemAsync(library.Id, VideoKinds.Season, "S1", missing.Id, index: 1);
        await host.AddItemAsync(library.Id, VideoKinds.Episode, "S0E1", missingSpecials.Id, index: 1);
        await host.AddItemAsync(library.Id, VideoKinds.Episode, "S1E1", missingS1.Id, index: 1);
        var empty = await host.AddItemAsync(library.Id, VideoKinds.Show, "No seasons");
        var user = await BrowseSeed.UserAsync(host, library.Id);

        Assert.Equal(new PlayTargetView(special.Id, specials.Id, 0, 4, false, 0, null, specials.Id), await ViewAsync(host, onlySpecials.Id, user));
        Assert.Equal(missingS1.Id, await OpenSeasonOfConflictAsync(await TargetAsync(host, missing.Id, user)));
        Assert.Null(await OpenSeasonOfConflictAsync(await TargetAsync(host, missingS1.Id, user)));
        Assert.Null(await OpenSeasonOfConflictAsync(await TargetAsync(host, empty.Id, user)));
    }
}
