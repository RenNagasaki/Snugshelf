using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Items;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Security;
using Snugshelf.Data.History;
using Snugshelf.Import;
using Snugshelf.Import.Matching;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Import.Runs;

/// <summary>Job <c>import-run</c> gegen die Fake-Quelle, beide Provider (IMPORT „Tests“, Plan <c>m35-merge</c>).</summary>
public sealed class ImportRunTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = RunHarness.T0;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Dry_run_writes_nothing_and_lists_unmatched_items(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.AddRange([RunHarness.Movie("m1", "603", addedAt: T0.AddYears(-5)), RunHarness.Movie("m2", "999")]);
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 2, [1, 2], watched: true, watchedAt: T0), RunHarness.State("m2", 1, [3]));

        var (_, run) = await h.RunAsync(dryRun: true);

        var report = run!.Report!;
        Assert.Equal(ImportRunStatus.Succeeded, run.Status);
        Assert.True(run.DryRun);
        var unmatched = Assert.Single(report.UnmatchedItems);
        Assert.Equal(("m2", "noMatch"), (unmatched.SourceItemKey, unmatched.Reason));
        var library = Assert.Single(report.Libraries);
        Assert.Equal((2L, 1L, 0.5), (library.Items, library.Unmatched, library.UnmatchedRatio));
        var counters = Assert.Single(report.Users);
        Assert.Equal((user, 1L, 1L, 2L, 1L), (counters.UserId, counters.Imported, counters.Unmatched, counters.Plays, counters.ParkedPlays));
        Assert.False(report.BaselineSet);
        await using var db = await h.Host.ContextAsync();
        Assert.False(await db.PlayEvents.AnyAsync(Ct));
        Assert.False(await db.ImportSourceItems.AnyAsync(Ct));
        Assert.False(await db.ImportRecords.AnyAsync(Ct));
        Assert.False(await db.UserItemStates.AnyAsync(Ct));
        Assert.All(await db.Items.Select(i => i.AddedAtSource).ToListAsync(Ct), s => Assert.Equal(AddedAtSource.Scan, s));
        Assert.Null((await db.Libraries.SingleAsync(l => l.Id == h.LibraryId, Ct)).HistoryBaselineAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_source_items_with_the_same_key_are_imported_as_one(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", "603");
        var older = RunHarness.Movie("m1", "603", path: "/source/movies-4k/Matrix.mkv", addedAt: T0.AddYears(-5)) with
        {
            ExternalIds = new Dictionary<string, string> { ["tmdb"] = "603", ["imdb"] = "tt0133093" },
        };
        var newer = RunHarness.Movie("m1", "603", path: "/source/movies/Matrix.mkv", addedAt: T0.AddYears(-2));
        h.Fake.Items.AddRange([newer, older]);
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 2, [1, 2], watched: true, watchedAt: T0.AddDays(2)));

        var (_, dry) = await h.RunAsync(dryRun: true);
        var (_, run) = await h.RunAsync();

        Assert.Equal(ImportRunStatus.Succeeded, dry!.Status);
        Assert.Equal(ImportRunStatus.Succeeded, run!.Status);
        Assert.Equal(1L, Assert.Single(run.Report!.Libraries).Items);
        Assert.Equal(1, Assert.Single(run.Report.Users).Imported);
        Assert.Equal(2, (await h.EventsAsync(user)).Count);
        var state = (await h.StateAsync(user, movie.Id))!;
        Assert.Equal((2, true), (state.PlayCount, state.Watched));
        await using var db = await h.Host.ContextAsync();
        var row = await db.ImportSourceItems.SingleAsync(Ct);
        Assert.Equal((ImportMatchStatus.Matched, movie.Id), (row.Status, row.ItemId));
        Assert.Equal(SourcePaths.Key("/source/movies/Matrix.mkv", SourcePlatform.Posix), row.SourcePath);
        Assert.Equal(["imdb=tt0133093", "tmdb=603"],
            (await db.ImportSourceItemKeys.Where(k => k.ImportSourceItemId == row.Id).ToListAsync(Ct)).Select(k => k.Provider + "=" + k.Value).Order().ToArray());
        var item = await db.Items.SingleAsync(i => i.Id == movie.Id, Ct);
        Assert.Equal((T0.AddYears(-5), AddedAtSource.Import), (item.AddedAt, item.AddedAtSource));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Importing_twice_is_importing_once_and_offsets_follow_D31(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603", addedAt: T0.AddYears(-5)));
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 5, [1, 2], watched: true, watchedAt: T0.AddDays(2), rating: 80));

        var (_, first) = await h.RunAsync();
        var (_, second) = await h.RunAsync();

        Assert.Equal(1, Assert.Single(first!.Report!.Users).Imported);
        Assert.Equal((0L, 1L, 0L), (Assert.Single(second!.Report!.Users).Imported, second.Report.Users[0].Unchanged, second.Report.Users[0].Plays));
        Assert.Equal(2, (await h.EventsAsync(user)).Count);
        var state = (await h.StateAsync(user, movie.Id))!;
        Assert.Equal((5, true, 80), (state.PlayCount, state.Watched, state.Rating));
        await using (var db = await h.Host.ContextAsync())
        {
            var item = await db.Items.SingleAsync(i => i.Id == movie.Id, Ct);
            Assert.Equal((T0.AddYears(-5), AddedAtSource.Import), (item.AddedAt, item.AddedAtSource));
            Assert.Equal(3, (await db.ImportRecords.SingleAsync(Ct)).ImportedPlayOffset);
        }

        // Eigenes Play danach → 6, Neuaufbau → weiterhin 6, ein weiterer Lauf → 6.
        await using (var db = await h.Host.ContextAsync())
        {
            db.PlayEvents.Add(new PlayEvent { UserId = user, ItemId = movie.Id, PlayedAt = T0.AddDays(10), Origin = PlayOrigin.Manual });
            await db.SaveChangesAsync(Ct);
            await h.Host.Host.Services.GetRequiredService<IPlayCountRebuilder>().RebuildAsync(db, null, [movie.Id], Ct);
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(6, (await h.StateAsync(user, movie.Id))!.PlayCount);
        await h.RunAsync();
        Assert.Equal(6, (await h.StateAsync(user, movie.Id))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_earlier_import_replaces_a_provider_date_and_clears_the_provider(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var matrix = await h.AddMovieAsync("Matrix", "603");
        var heat = await h.AddMovieAsync("Heat", "949");
        await using (var db = await h.Host.ContextAsync())
        {
            foreach (var (id, at) in new[] { (matrix.Id, T0.AddYears(-1)), (heat.Id, T0.AddYears(-5)) })
            {
                await db.Items.Where(i => i.Id == id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAt, at)
                    .SetProperty(i => i.AddedAtSource, AddedAtSource.Provider).SetProperty(i => i.AddedAtProvider, ArrSeam.AddonId), Ct);
            }
        }
        h.Fake.Items.AddRange([RunHarness.Movie("m1", "603", addedAt: T0.AddYears(-5)), RunHarness.Movie("m2", "949", addedAt: T0.AddYears(-1))]);
        await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 1, [1]), RunHarness.State("m2", 1, [2]));

        var (_, run) = await h.RunAsync();

        Assert.Equal(ImportRunStatus.Succeeded, run!.Status);
        await using (var db = await h.Host.ContextAsync())
        {
            var items = await db.Items.Where(i => i.Id == matrix.Id || i.Id == heat.Id).ToDictionaryAsync(i => i.Title, Ct);
            Assert.Equal((T0.AddYears(-5), AddedAtSource.Import, (string?)null), (items["Matrix"].AddedAt, items["Matrix"].AddedAtSource, items["Matrix"].AddedAtProvider));
            Assert.Equal((T0.AddYears(-5), AddedAtSource.Provider, ArrSeam.AddonId), (items["Heat"].AddedAt, items["Heat"].AddedAtSource, items["Heat"].AddedAtProvider));
        }
        var view = JsonDocument.Parse(await (await h.Host.SendAsync(HttpMethod.Get, $"/items/{matrix.Id}")).Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal(("import", JsonValueKind.Null), (view.GetProperty("addedAtSource").GetString(), view.GetProperty("addedAtProvider").ValueKind));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_plays_in_the_source_and_one_in_snugshelf_are_three(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        var user = await h.AddAccountAsync("a");
        await using (var db = await h.Host.ContextAsync())
        {
            db.PlayEvents.Add(new PlayEvent { UserId = user, ItemId = movie.Id, PlayedAt = T0.AddDays(20), Origin = PlayOrigin.Manual });
            await db.SaveChangesAsync(Ct);
        }
        h.SetStates("a", RunHarness.State("m1", 2, [1, 2]));

        await h.RunAsync();

        Assert.Equal(3, (await h.StateAsync(user, movie.Id))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_source_items_on_one_item_add_up(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.AddRange([RunHarness.Movie("m1", "603"), RunHarness.Movie("m2", "603")]);
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 5, [1]), RunHarness.State("m2", 2, [2, 3]));

        await h.RunAsync();

        Assert.Equal(7, (await h.StateAsync(user, movie.Id))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unmatched_plays_are_parked_and_follow_a_later_match(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 3, [1, 2, 3], watched: true, watchedAt: T0.AddDays(3)));

        var (_, first) = await h.RunAsync();
        Assert.Equal(3, Assert.Single(first!.Report!.Users).ParkedPlays);
        Assert.All(await h.EventsAsync(user), e => Assert.Null(e.ItemId));
        Assert.False(await AnyStateAsync(h));

        // Item kommt später, das Abbild bleibt gleich (D47): Der nächste Lauf ordnet zu, die geparkten Events ziehen mit.
        var movie = await h.AddMovieAsync("Matrix", "603");
        h.SetStates("a", RunHarness.State("m1", 3, [3], watched: true, watchedAt: T0.AddDays(3)));
        await h.RunAsync();

        var events = await h.EventsAsync(user);
        Assert.Equal(3, events.Count);
        Assert.All(events, e => Assert.Equal(movie.Id, e.ItemId));
        var state = (await h.StateAsync(user, movie.Id))!;
        Assert.Equal((3, true), (state.PlayCount, state.Watched));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Missing_source_items_lose_their_offset_until_found_again(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        var movie = await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 5, [1]));
        await h.RunAsync();
        Assert.Equal(5, (await h.StateAsync(user, movie.Id))!.PlayCount);

        var items = h.Fake.Items.ToList();
        h.Fake.Items.Clear();
        h.SetStates("a");
        var (_, missing) = await h.RunAsync();
        Assert.Equal(1, missing!.Report!.MissingSourceItems);
        Assert.Equal(1, (await h.StateAsync(user, movie.Id))!.PlayCount);

        h.Fake.Items.AddRange(items);
        h.SetStates("a", RunHarness.State("m1", 5, [1]));
        await h.RunAsync();
        await using var db = await h.Host.ContextAsync();
        Assert.Null((await db.ImportSourceItems.SingleAsync(Ct)).MissingSince);
        Assert.Equal(5, (await h.StateAsync(user, movie.Id))!.PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Known_history_key_with_another_time_reports_a_reset_of_the_source(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 1, [1]));
        await h.RunAsync();

        // D90: Restore der Quelle vergibt die Historie-ID 1 neu, an eine andere Wiedergabe.
        var state = RunHarness.State("m1", 2, [1]) with { Plays = [RunHarness.Play(1), new SourcePlay("1:" + T0.AddDays(9).ToUnixTimeSeconds(), T0.AddDays(9))] };
        h.SetStates("a", state);
        var (_, run) = await h.RunAsync();

        Assert.True(run!.Report!.SourceResetSuspected);
        Assert.Equal(2, (await h.EventsAsync(user)).Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Swapped_instance_fails_without_writing(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 1, [1]));
        h.Fake.InstanceKey = "another-server";

        var (job, run) = await h.RunAsync(expected: JobState.Failed);

        Assert.Equal(ImportErrors.SourceInstanceMismatch, job.Error);
        Assert.Equal(ImportRunStatus.Failed, run!.Status);
        Assert.Empty(await h.EventsAsync(user));
        await using var db = await h.Host.ContextAsync();
        Assert.True(await db.AdminNotices.AnyAsync(n => n.Code == ImportErrors.SourceInstanceMismatch, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Run_without_a_finished_scan_fails_after_scan_wait_hours(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        h.Host.Host.Services.GetRequiredService<SnugshelfSettings>().Import.ScanWaitHours = 0;

        var (job, run) = await h.RunAsync(expected: JobState.Failed);

        Assert.Equal(ImportErrors.ScanWaitExpired, job.Error);
        Assert.Equal(ImportRunStatus.Failed, run!.Status);
        await using var db = await h.Host.ContextAsync();
        Assert.True(await db.AdminNotices.AnyAsync(n => n.Code == ImportErrors.ScanWaitExpired, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Waiting_run_starts_once_the_scan_is_done(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var accepted = await h.Host.ReadAsync<RunHarness.JobAcceptedView>(
            await h.Host.SendAsync(HttpMethod.Post, "/import/runs", new { importSourceId = h.SourceId, dryRun = true }), HttpStatusCode.Accepted);

        // Zweiter Start, solange der erste wartet → 409 (R-M5).
        var second = await h.Host.SendAsync(HttpMethod.Post, "/import/runs", new { importSourceId = h.SourceId, dryRun = true });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(ImportErrors.RunActive, await ItemHost.CodeAsync(second));

        await Task.Delay(200, Ct);
        await h.MarkScannedAsync();
        await h.Host.WaitForJobAsync(accepted.JobId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Concurrent_starts_never_write_twice(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        await h.AddMovieAsync("Matrix", "603");
        h.Fake.Items.Add(RunHarness.Movie("m1", "603"));
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 3, [1, 2, 3]));

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            h.Host.SendAsync(HttpMethod.Post, "/import/runs", new { importSourceId = h.SourceId, dryRun = false })));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict, r.StatusCode.ToString()));
        foreach (var response in responses.Where(r => r.StatusCode == HttpStatusCode.Accepted))
            await h.Host.WaitForJobAsync((await h.Host.ReadAsync<RunHarness.JobAcceptedView>(response, HttpStatusCode.Accepted)).JobId);
        Assert.Equal(3, (await h.EventsAsync(user)).Count);
        await using var db = await h.Host.ContextAsync();
        Assert.All(await db.ImportRuns.ToListAsync(Ct), r => Assert.Equal(ImportRunStatus.Succeeded, r.Status));
        Assert.Equal(3, (await db.UserItemStates.SingleAsync(Ct)).PlayCount);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Path_mapping_matches_a_windows_path_backwards(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        h.Fake.Platform = SourcePlatform.Windows;
        var movie = await h.AddMovieAsync("Matrix", null, "Matrix (1999)/Matrix.mkv");
        await h.SetPathMappingsAsync(new PathMapping(@"D:\Filme", h.Folder));
        h.Fake.Items.Add(RunHarness.Movie("m1", null, @"d:\filme\matrix (1999)\MATRIX.mkv"));
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("m1", 1, [1]));

        await h.RunAsync();

        Assert.Equal(1, (await h.StateAsync(user, movie.Id))!.PlayCount);
        await using var db = await h.Host.ContextAsync();
        Assert.Equal(SourcePlatform.Windows, (await db.ImportSources.SingleAsync(s => s.Id == h.SourceId, Ct)).Platform);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Baseline_is_set_by_a_full_run_and_never_with_unavailable_accounts(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        await h.AddAccountAsync("a");
        var away = await h.AddAccountAsync("b", SourceAccountAccess.Unavailable);
        _ = away;

        var (_, run) = await h.RunAsync();
        Assert.False(run!.Report!.BaselineSet);
        Assert.Equal(["b"], run.Report.AccountsUnavailable);
        Assert.Null(await BaselineAsync(h));
        var confirm = await h.Host.SendAsync(HttpMethod.Post, $"/import/runs/{run.Id}/confirm-baseline");
        Assert.Equal(HttpStatusCode.Conflict, confirm.StatusCode);
        Assert.Equal(ImportErrors.BaselineNotEligible, await ItemHost.CodeAsync(confirm));

        h.Fake.Accounts.RemoveAll(a => a.Key == "b");
        h.Fake.Accounts.Add(new SourceAccount("b", "b", null, SourceAccountAccess.Full));
        var (_, full) = await h.RunAsync();
        Assert.True(full!.Report!.BaselineSet);
        Assert.NotNull(await BaselineAsync(h));
        await using var db = await h.Host.ContextAsync();
        Assert.True(await db.SecurityAudits.AnyAsync(a => a.Kind == SecurityAuditKind.HistoryBaselineSet, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task History_only_accounts_need_a_confirmation_on_the_newest_executed_run(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        await h.AddAccountAsync("friend", SourceAccountAccess.HistoryOnly);

        var (_, older) = await h.RunAsync();
        Assert.True(older!.Report!.BaselineNeedsConfirmation);
        Assert.Equal(["friend"], older.Report.AccountsWithReadGaps);
        var (_, newer) = await h.RunAsync();
        await h.RunAsync(dryRun: true);

        var atOlder = await h.Host.SendAsync(HttpMethod.Post, $"/import/runs/{older.Id}/confirm-baseline");
        Assert.Equal(HttpStatusCode.Conflict, atOlder.StatusCode);
        var unknown = await h.Host.SendAsync(HttpMethod.Post, $"/import/runs/{Guid.CreateVersion7()}/confirm-baseline");
        Assert.Equal(ImportErrors.RunNotFound, await ItemHost.CodeAsync(unknown));

        var views = await h.Host.ReadAsync<List<HistoryBaselineView>>(await h.Host.SendAsync(HttpMethod.Post, $"/import/runs/{newer!.Id}/confirm-baseline"));
        Assert.Equal(h.LibraryId, Assert.Single(views).LibraryId);
        Assert.True((await h.GetRunAsync(newer.Id)).Report!.BaselineSet);

        // Idempotent (R-N11), auch am älteren Lauf.
        var again = await h.Host.ReadAsync<List<HistoryBaselineView>>(await h.Host.SendAsync(HttpMethod.Post, $"/import/runs/{older.Id}/confirm-baseline"));
        Assert.Equal(views[0].HistoryBaselineAt, Assert.Single(again).HistoryBaselineAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_baseline_endpoint_sets_the_baseline(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        var at = DateTimeOffset.UtcNow.AddDays(-3);

        var view = await h.Host.ReadAsync<HistoryBaselineView>(await h.Host.SendAsync(HttpMethod.Post, $"/libraries/{h.LibraryId}/history-baseline", new { at }));
        var future = await h.Host.SendAsync(HttpMethod.Post, $"/libraries/{h.LibraryId}/history-baseline", new { at = DateTimeOffset.UtcNow.AddDays(1) });
        var unknown = await h.Host.SendAsync(HttpMethod.Post, $"/libraries/{Guid.CreateVersion7()}/history-baseline");

        Assert.Equal(at.ToUnixTimeSeconds(), view.HistoryBaselineAt.ToUnixTimeSeconds());
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(at.ToUnixTimeSeconds(), (await BaselineAsync(h))!.Value.ToUnixTimeSeconds());
        var now = await h.Host.ReadAsync<HistoryBaselineView>(await h.Host.SendAsync(HttpMethod.Post, $"/libraries/{h.LibraryId}/history-baseline"));
        Assert.True(now.HistoryBaselineAt > at);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Report_lists_and_exports_as_csv(DatabaseKind kind)
    {
        await using var h = await RunHarness.StartAsync(kind, postgres);
        await h.MarkScannedAsync();
        h.Fake.Items.Add(RunHarness.Movie("m1", "777"));
        await h.AddAccountAsync("a");
        var (_, run) = await h.RunAsync(dryRun: true);

        var list = await h.Host.ReadAsync<List<ImportRunView>>(await h.Host.SendAsync(HttpMethod.Get, $"/import/runs?importSourceId={h.SourceId}"));
        var csv = await (await h.Host.SendAsync(HttpMethod.Get, $"/import/runs/{run!.Id}?format=csv")).Content.ReadAsStringAsync(Ct);

        Assert.Null(Assert.Single(list).Report);
        Assert.Contains("unmatched,", csv, StringComparison.Ordinal);
        Assert.Contains("m1", csv, StringComparison.Ordinal);
    }

    private static async Task<bool> AnyStateAsync(ImportHarness h)
    {
        await using var db = await h.Host.ContextAsync();
        return await db.UserItemStates.AnyAsync(Ct);
    }

    private static async Task<DateTimeOffset?> BaselineAsync(ImportHarness h)
    {
        await using var db = await h.Host.ContextAsync();
        return (await db.Libraries.AsNoTracking().SingleAsync(l => l.Id == h.LibraryId, Ct)).HistoryBaselineAt;
    }
}
