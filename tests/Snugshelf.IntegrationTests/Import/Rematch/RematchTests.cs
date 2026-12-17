using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Import;
using Snugshelf.Import.Rematch;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Runs;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Import.Rematch;

/// <summary>
/// Neuabgleich ohne Quelle (IMPORT „Neuabgleich bei geänderter Identität“, „Tests“, D31, D40, D47, D48), beide Provider. Die
/// Quelle ist nach dem ersten Lauf aus (<c>Reachable = false</c>): alles läuft über das gespeicherte Abbild.
/// </summary>
public sealed class RematchTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = RunHarness.T0;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task New_identity_matches_the_parked_source_item_and_again_changes_nothing(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", null, "matrix.mkv");
        var user = await h.AddAccountAsync("a");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        h.SetStates("a", RunHarness.State("m1", 3, [1, 2], watched: true, watchedAt: T0.AddDays(5), rating: 80));
        await h.RunAsync();
        Assert.All(await h.EventsAsync(user), e => Assert.Null(e.ItemId));
        h.Fake.Reachable = false;

        await h.SetExternalIdAsync(movie.Id, "tmdb", "603");
        var job = await h.IdentityChangedAsync(h.LibraryId, movie.Id);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(1, job.Result()[RematchResults.Rematched]);
        var row = await h.SourceItemAsync("m1");
        Assert.Equal((ImportMatchStatus.Matched, movie.Id, ImportMatchedBy.Auto), (row.Status, row.ItemId, row.MatchedBy));
        Assert.All(await h.EventsAsync(user), e => Assert.Equal(movie.Id, e.ItemId));
        var state = await h.StateAsync(user, movie.Id);
        Assert.Equal((3, true, 80), (state!.PlayCount, state.Watched, state.Rating));
        var changedAt = state.WatchedChangedAt;

        // Wieder dasselbe Item: nichts ändert sich, auch WatchedChangedAt nicht.
        var again = await h.IdentityChangedAsync(h.LibraryId, movie.Id);
        Assert.Equal(1, again.Result()[RematchResults.SameItem]);
        var after = await h.StateAsync(user, movie.Id);
        Assert.Equal((3, true, changedAt, state.Version), (after!.PlayCount, after.Watched, after.WatchedChangedAt, after.Version));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fix_match_to_another_item_moves_everything_and_cleans_the_previous_item(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var wrong = await h.AddMovieAsync("Wrong", "603", "wrong.mkv");
        var right = await h.AddMovieAsync("Right", null, "right.mkv");
        var user = await h.AddAccountAsync("a");
        var other = await h.AddAccountAsync("b");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        h.SetStates("a", RunHarness.State("m1", 2, [1], watched: true, watchedAt: T0.AddDays(5), rating: 80));
        h.SetStates("b", RunHarness.State("m1", 1, [2], watched: true, watchedAt: T0.AddDays(5)));
        await h.RunAsync();
        Assert.Equal(2, (await h.StateAsync(user, wrong.Id))!.PlayCount);
        h.Fake.Reachable = false;

        // User b hat danach in Snugshelf selbst „gesehen“ gesetzt: das bleibt am vorigen Item.
        await using (var db = await h.Host.ContextAsync())
        {
            await db.UserItemStates.Where(s => s.UserId == other && s.ItemId == wrong.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.WatchedChangedAt, T0.AddDays(20)), Ct);
        }

        await h.SetExternalIdAsync(wrong.Id, "tmdb", "999");
        await h.SetExternalIdAsync(right.Id, "tmdb", "603");
        var job = await h.IdentityChangedAsync(h.LibraryId, wrong.Id, right.Id);

        Assert.Equal(1, job.Result()[RematchResults.Rematched]);
        Assert.Equal(right.Id, (await h.SourceItemAsync("m1")).ItemId);
        Assert.All(await h.EventsAsync(user), e => Assert.Equal(right.Id, e.ItemId));
        var moved = await h.StateAsync(user, right.Id);
        Assert.Equal((2, true, 80), (moved!.PlayCount, moved.Watched, moved.Rating));
        var previous = await h.StateAsync(user, wrong.Id);
        Assert.Equal((0, false, (int?)null), (previous!.PlayCount, previous.Watched, previous.Rating));
        Assert.True((await h.StateAsync(other, wrong.Id))!.Watched);
        Assert.Equal(0, (await h.StateAsync(other, wrong.Id))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Lost_identity_parks_the_events(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", "603", "matrix.mkv");
        var user = await h.AddAccountAsync("a");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        h.SetStates("a", RunHarness.State("m1", 4, [1, 2]));
        await h.RunAsync();
        Assert.Equal(4, (await h.StateAsync(user, movie.Id))!.PlayCount);
        h.Fake.Reachable = false;

        await h.SetExternalIdAsync(movie.Id, "tmdb", null);
        var job = await h.IdentityChangedAsync(h.LibraryId, movie.Id);

        Assert.Equal(1, job.Result()[RematchResults.Unmatched]);
        Assert.Equal(ImportMatchStatus.Unmatched, (await h.SourceItemAsync("m1")).Status);
        Assert.All(await h.EventsAsync(user), e => Assert.Null(e.ItemId));
        Assert.Equal(2, (await h.EventsAsync(user)).Count);
        Assert.Equal(0, (await h.StateAsync(user, movie.Id))!.PlayCount);
        await using var db = await h.Host.ContextAsync();
        Assert.All(await db.ImportRecords.ToListAsync(Ct), r => Assert.Equal(0, r.ImportedPlayOffset));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Other_library_and_other_kind_are_never_matched(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var otherFolder = h.Host.Folder("movies2");
        var otherLibrary = await h.Host.CreateLibraryAsync("Movies 2", ItemHost.Movies, otherFolder);
        await using (var db = await h.Host.ContextAsync())
        {
            db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = h.SourceId, SourceLibraryKey = "9", LibraryId = otherLibrary.Id });
            await db.SaveChangesAsync(Ct);
        }
        h.Fake.Libraries.Add(new SourceLibrary("9", "Movies 2", ImportItemKind.Movie, T0.AddYears(-1)));
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", null, "matrix.mkv");
        var user = await h.AddAccountAsync("a");
        h.Fake.Items.Add(RunHarness.Movie("m9", "603", library: "9"));
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        h.Fake.Items.Add(new SourceItem("s1", "1", ImportItemKind.Show, new Dictionary<string, string> { ["tmdb"] = "603" }, null, null, "Show", null, null, false));
        h.SetStates("a", RunHarness.State("m9", 1, [1]), RunHarness.State("m1", 1, [2]), RunHarness.State("s1", 1, [3]));
        await h.RunAsync();
        h.Fake.Reachable = false;

        await h.SetExternalIdAsync(movie.Id, "tmdb", "603");
        await h.IdentityChangedAsync(h.LibraryId, movie.Id);

        Assert.Equal(movie.Id, (await h.SourceItemAsync("m1")).ItemId);
        Assert.Equal(ImportMatchStatus.Unmatched, (await h.SourceItemAsync("m9")).Status);
        Assert.Equal(ImportMatchStatus.Unmatched, (await h.SourceItemAsync("s1")).Status);
        Assert.Equal(1, (await h.StateAsync(user, movie.Id))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Path_match_uses_the_current_path_mapping_of_an_archived_source(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", null, "matrix.mkv");
        var user = await h.AddAccountAsync("a");
        h.Fake.Items.Add(RunHarness.Movie("m1", null, path: "/plex/movies/matrix.mkv"));
        h.SetStates("a", RunHarness.State("m1", 1, [1]));
        await h.RunAsync();
        Assert.Equal(ImportMatchStatus.Unmatched, (await h.SourceItemAsync("m1")).Status);
        await using (var db = await h.Host.ContextAsync())
            await db.ImportSources.Where(s => s.Id == h.SourceId).ExecuteUpdateAsync(u => u.SetProperty(s => s.ArchivedAt, T0), Ct);
        await h.SetPathMappingsAsync(new Core.Paths.PathMapping("/plex/movies", h.Folder));

        await h.IdentityChangedAsync(h.LibraryId, movie.Id);

        Assert.Equal(movie.Id, (await h.SourceItemAsync("m1")).ItemId);
        Assert.Equal(1, (await h.StateAsync(user, movie.Id))!.PlayCount);
    }

    private sealed record ShowSetup(Guid LibraryId, Guid Show, Guid Episode, string Folder);

    /// <summary>Serien-Bibliothek „2“ mit einer Serie ohne IDs, Staffel 1, Folge 2 (Datei S01E02.mkv).</summary>
    private static async Task<ShowSetup> AddShowAsync(ImportHarness h)
    {
        var folder = h.Host.Folder("shows");
        var library = await h.Host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        var show = await h.Host.AddItemAsync(library.Id, VideoKinds.Show, "Firefly");
        var season = await h.Host.AddItemAsync(library.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var episode = await h.Host.AddItemAsync(library.Id, VideoKinds.Episode, "E2", season.Id, Path.Combine(folder, "S01E02.mkv"), index: 2);
        await using var db = await h.Host.ContextAsync();
        db.ImportSourceLibraries.Add(new ImportSourceLibrary { ImportSourceId = h.SourceId, SourceLibraryKey = "2", LibraryId = library.Id });
        await db.SaveChangesAsync(Ct);
        h.Fake.Libraries.Add(new SourceLibrary("2", "Shows", ImportItemKind.Show, T0.AddYears(-1)));
        return new ShowSetup(library.Id, show.Id, episode.Id, folder);
    }

    private static SourceItem SourceEpisode(string numbering) => new("e2", "2", ImportItemKind.Episode, new Dictionary<string, string>(),
        new SourceEpisode(new Dictionary<string, string> { ["tvdb"] = "78874" }, 1, 2, numbering, null), null, "E2", null, null, false);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fix_match_of_a_show_matches_its_episodes_by_show_id_and_numbers(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var show = await AddShowAsync(h);
        await h.MarkScannedAsync();
        var user = await h.AddAccountAsync("a");
        h.Fake.Items.Add(SourceEpisode(EpisodeOrderingRules.File));
        h.SetStates("a", RunHarness.State("e2", 1, [1]));
        await h.RunAsync();
        Assert.Equal(ImportMatchStatus.Unmatched, (await h.SourceItemAsync("e2")).Status);
        h.Fake.Reachable = false;

        await h.SetExternalIdAsync(show.Show, "tvdb", "78874");
        await h.IdentityChangedAsync(show.LibraryId, show.Show);

        Assert.Equal(show.Episode, (await h.SourceItemAsync("e2")).ItemId);
        Assert.Equal(1, (await h.StateAsync(user, show.Episode))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Changing_FileNumbering_rematches_the_library_in_one_job(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var show = await AddShowAsync(h);
        await h.SetExternalIdAsync(show.Show, "tvdb", "78874");
        await h.MarkScannedAsync();
        var user = await h.AddAccountAsync("a");
        h.Fake.Items.Add(SourceEpisode("tvdb.dvd"));
        h.SetStates("a", RunHarness.State("e2", 1, [1]));
        await h.RunAsync();
        Assert.Equal(ImportMatchStatus.Unmatched, (await h.SourceItemAsync("e2")).Status);
        h.Fake.Reachable = false;

        var before = await h.RematchJobsAsync();
        var response = await h.Host.SendAsync(HttpMethod.Put, $"/libraries/{show.LibraryId}", new { name = "Shows", folders = new[] { show.Folder }, settings = new { FileNumbering = "tvdb.dvd" } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var job = await h.NextRematchAsync(before);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Contains(show.LibraryId.ToString(), job.Parameters, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(show.Episode, (await h.SourceItemAsync("e2")).ItemId);
        Assert.Equal(1, (await h.StateAsync(user, show.Episode))!.PlayCount);
        await using var db = await h.Host.ContextAsync();
        Assert.False(await db.Jobs.AnyAsync(j => j.Kind == JobKinds.MetadataRefresh && j.TargetId == show.LibraryId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rematch_waits_for_a_running_import_of_the_same_source(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", null, "matrix.mkv");
        var user = await h.AddAccountAsync("a");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        h.SetStates("a", RunHarness.State("m1", 1, [1]));
        await h.RunAsync();
        await h.SetExternalIdAsync(movie.Id, "tmdb", "603");

        var locks = h.Host.Host.Services.GetRequiredService<IJobLock>();
        var held = await locks.AcquireAsync(JobLockKeys.ImportSource(h.SourceId), Ct);
        var before = await h.RematchJobsAsync();
        h.Host.Host.Services.GetRequiredService<Core.Events.IEventBus>().Publish(new Core.Events.ItemIdentityChanged(h.LibraryId, [movie.Id]));
        await Task.Delay(300, Ct);
        Assert.Equal(ImportMatchStatus.Unmatched, (await h.SourceItemAsync("m1")).Status);
        await held.DisposeAsync();
        await h.NextRematchAsync(before);

        Assert.Equal(movie.Id, (await h.SourceItemAsync("m1")).ItemId);
        Assert.Equal(1, (await h.StateAsync(user, movie.Id))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_items_are_skipped(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.AddImportedAsync(await h.Host.AddUserAsync(), null, "m1", 1, 0);
        var job = await h.RematchAsync(new ImportRematchJobParameters(ItemIds: [Guid.CreateVersion7()]));
        Assert.Equal(0, job.Result()[RematchResults.Candidates]);
    }
}
