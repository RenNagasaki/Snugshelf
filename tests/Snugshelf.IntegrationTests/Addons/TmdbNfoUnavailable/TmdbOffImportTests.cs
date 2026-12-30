using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUnavailable;

/// <summary>Plex runs while <c>snugshelf.tmdb</c> is off: matches through the TMDB episode ids and the watchlist. Both databases.</summary>
public sealed class TmdbOffImportTests(PostgresFixture postgres)
{
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_import_run_matches_the_same_episodes_as_before(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        await scene.ImportAsync(watchlist: false);
        var matches = await scene.MatchesAsync();
        Assert.Equal(
            [
                ("1:plex://movie/11", ImportMatchStatus.Matched, (Guid?)scene.Matrix), ("2:plex://episode/21", ImportMatchStatus.Matched, scene.Arrival),
                ("2:plex://episode/22", ImportMatchStatus.Matched, scene.Departure), ("3:plex://episode/31", ImportMatchStatus.Matched, scene.Spark),
                ("3:plex://episode/32", ImportMatchStatus.Unmatched, null),
            ],
            matches.Select(m => (m.Source, m.Status, m.Item)));
        var before = await scene.RowsAsync();
        await scene.ForgetMatchesAsync();

        await scene.RestartAsync(tmdb: false, nfo: true);
        await scene.RefreshAllAsync();
        var run = await scene.ImportAsync(watchlist: false);

        Assert.Equal(matches, await scene.MatchesAsync());
        Assert.Equal([("1", 1L, 0L, 0L), ("2", 2L, 0L, 0L), ("3", 2L, 1L, 0L)],
            run.Report!.Libraries.OrderBy(l => l.SourceLibraryKey, StringComparer.Ordinal).Select(l => (l.SourceLibraryKey, l.Items, l.Unmatched, l.Conflicts)));
        Assert.Empty((await scene.RowsAsync()).ChangesSince(before));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_watchlist_entry_of_a_title_on_the_shelf_marks_it_and_the_sync_deletes_nothing(DatabaseKind kind)
    {
        await using var scene = await TmdbNfoScene.StartAsync(kind, postgres);
        await scene.ImportAsync(watchlist: false);
        var before = await scene.RowsAsync();
        await scene.RestartAsync(tmdb: false, nfo: true);

        var report = (await scene.ImportAsync(watchlist: true)).Report!.Watchlist!;

        Assert.Equal((1L, 1L, 0L, (string?)null), (report.OnShelf, report.Wishes, report.Unchanged, report.Error));
        var changes = (await scene.RowsAsync()).ChangesSince(before);
        var mark = $"UserItemState {scene.Reader}/{scene.Matrix}.";
        Assert.DoesNotContain(changes, c => !c.StartsWith(mark, StringComparison.Ordinal) && !c.StartsWith("+ WatchlistWish ", StringComparison.Ordinal));
        Assert.Single(changes, c => c.StartsWith("+ WatchlistWish ", StringComparison.Ordinal));
        Assert.Contains(mark + "WatchlistAddedAt: null -> \"2023-11-14T22:13:20+00:00\"", changes);
        var wishes = (await scene.JsonAsync("/discover/watchlist", scene.Reader)).AsArray().Select(w => (string)w!["catalogueId"]!);
        Assert.Equal(["tmdb:1500", "tmdb:550", "tmdb:6602"], wishes.Order(StringComparer.Ordinal));

        var again = (await scene.ImportAsync(watchlist: true)).Report!.Watchlist!;
        Assert.Equal((0L, 0L, 2L, (string?)null), (again.OnShelf, again.Wishes, again.Unchanged, again.Error));
        Assert.Equal(before.Count<WatchlistWish>() + 1, (await scene.RowsAsync()).Count<WatchlistWish>());
        Assert.Empty(scene.TmdbCalls);
    }
}
