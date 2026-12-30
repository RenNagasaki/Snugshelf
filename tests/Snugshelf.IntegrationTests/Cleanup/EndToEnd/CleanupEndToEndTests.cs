using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions.Trash;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Cleanup.ArrDelete;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;

namespace Snugshelf.IntegrationTests.Cleanup.EndToEnd;

/// <summary>
/// Ende-zu-Ende-Fälle aus DELETION_RULES §Tests, die in Welle 1 keinen Besitzer hatten (Review M-11, Nachzug M4): echter Lauf
/// mit echtem Matcher, echter Aktion und echtem temporärem Dateisystem, echter Neustart nach <c>DELETE episodefile</c>,
/// Restore über <c>db restore</c> und einen neuen Host, Lauf gegen aufgezeichnete *arr-Antworten (Ausstiegskriterium M4, D20).
/// </summary>
public sealed class CleanupEndToEndTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CleanupConditionNode OlderThan30Days() => And(AddedOver(30));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Pending_then_keep_never_deletes_and_pending_without_keep_is_deleted_from_disk_and_library(DatabaseKind kind)
    {
        await using var h = await CleanupEndToEndHost.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "Kept (2001)/Kept (2001).mkv");
        ScanHarness.Write(root, "Gone (2002)/Gone (2002).mkv");
        var library = await h.CreateMovieLibraryAsync(root);
        var (kept, keptFile) = await h.MovieAsync("Kept");
        var (gone, goneFile) = await h.MovieAsync("Gone");
        h.Clock.Advance(TimeSpan.FromDays(40));
        var rule = await h.ArmedRuleAsync(library.Id, CleanupAction.DeleteFiles, graceDays: 7, OlderThan30Days());

        var first = await h.RunRuleAsync(rule.Id);

        Assert.Equal(JobState.Succeeded, first.State);
        Assert.Equal(CleanupCandidateState.Pending, (await h.ActiveCandidateAsync(kept.Id))!.State);
        Assert.Equal(CleanupCandidateState.Pending, (await h.ActiveCandidateAsync(gone.Id))!.State);
        Assert.True(File.Exists(keptFile.Path) && File.Exists(goneFile.Path));

        var keep = await h.SendAsync(HttpMethod.Post, $"/items/{kept.Id}/keep", new KeepRequest());
        Assert.Equal(HttpStatusCode.OK, keep.StatusCode);
        Assert.Equal(CleanupCandidateState.Kept, (await h.ActiveCandidateAsync(kept.Id))!.State);

        h.Clock.Advance(TimeSpan.FromDays(8));
        var second = await h.RunRuleAsync(rule.Id);
        await h.WaitForIdleAsync(JobKinds.Scan);

        Assert.Equal(JobState.Succeeded, second.State);
        Assert.True(File.Exists(keptFile.Path));
        Assert.False(File.Exists(goneFile.Path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(goneFile.Path)));
        await using var db = await h.ContextAsync();
        // Ausnahmen schlagen Regeln: kein neuer Kandidat neben der Markierung, der alte bleibt Kept.
        Assert.Equal([CleanupCandidateState.Kept], await db.CleanupCandidates.Where(c => c.ItemId == kept.Id).Select(c => c.State).ToListAsync(Ct));
        var deleted = await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.ItemId == gone.Id, Ct);
        Assert.Equal((CleanupCandidateState.Deleted, goneFile.Size), (deleted.State, deleted.Bytes));
        Assert.Equal([goneFile.Id], CleanupFiles.Read(deleted.FilesDeleted).Select(f => f.MediaFileId));
        // Der Teil-Scan nach dem Schritt nimmt das Item ohne Frist aus der Bibliothek, das andere bleibt.
        Assert.NotNull((await db.Items.AsNoTracking().SingleAsync(i => i.Id == gone.Id, Ct)).RemovedAt);
        Assert.Null((await db.Items.AsNoTracking().SingleAsync(i => i.Id == kept.Id, Ct)).RemovedAt);
        Assert.Equal(1, await db.CleanupAuditEntries.CountAsync(a => a.Action == CleanupAuditAction.Deleted && a.ItemId == gone.Id, Ct));
        Assert.False(await db.CleanupAuditEntries.AnyAsync(a => a.Action == CleanupAuditAction.Deleted && a.ItemId == kept.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_mount_stops_the_run_before_anything_is_moved_and_the_next_run_after_remount_moves_to_the_trash(DatabaseKind kind)
    {
        await using var h = await CleanupEndToEndHost.StartAsync(kind, postgres);
        var first = h.Folder("disk-a");
        var second = h.Folder("disk-b");
        ScanHarness.Write(first, "Alpha (2001)/Alpha (2001).mkv");
        ScanHarness.Write(second, "Beta (2002)/Beta (2002).mkv");
        var library = await h.CreateMovieLibraryAsync(first, second);
        var (alpha, alphaFile) = await h.MovieAsync("Alpha");
        var (beta, betaFile) = await h.MovieAsync("Beta");
        h.Clock.Advance(TimeSpan.FromDays(40));
        var rule = await h.ArmedRuleAsync(library.Id, CleanupAction.MoveToTrash, graceDays: 0, OlderThan30Days());
        // Platte B ausgehängt: der Mountpunkt bleibt als leerer Ordner stehen.
        var parked = Path.Combine(h.Db.Root, "unmounted");
        Directory.Move(second, parked);
        Directory.CreateDirectory(second);

        var failed = await h.RunRuleAsync(rule.Id);

        Assert.Equal((JobState.Failed, CleanupErrors.MountMissing), (failed.State, failed.Error));
        Assert.True(File.Exists(alphaFile.Path));
        Assert.Null(await h.ActiveCandidateAsync(alpha.Id));
        await using (var db = await h.ContextAsync())
        {
            Assert.Equal(CleanupRunState.Failed, (await db.CleanupRuns.AsNoTracking().SingleAsync(r => r.JobId == failed.Id, Ct)).State);
            var notice = await db.AdminNotices.AsNoTracking().SingleAsync(n => n.Code == CleanupErrors.MountMissing, Ct);
            Assert.Contains(second, notice.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(first, notice.Message, StringComparison.Ordinal);
            Assert.False(await db.TrashEntries.AnyAsync(Ct));
        }

        Directory.Delete(second);
        Directory.Move(parked, second);
        var next = await h.RunRuleAsync(rule.Id);
        await h.WaitForIdleAsync(JobKinds.Scan);

        Assert.Equal(JobState.Succeeded, next.State);
        await using var check = await h.ContextAsync();
        var entries = await check.TrashEntries.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(new Guid?[] { alpha.Id, beta.Id }.Order(), entries.Select(e => e.ItemId).Order());
        foreach (var (item, file, folder) in new[] { (alpha, alphaFile, first), (beta, betaFile, second) })
        {
            var entry = entries.Single(e => e.ItemId == item.Id);
            Assert.False(File.Exists(file.Path));
            Assert.True(File.Exists(entry.TrashPath));
            Assert.True(TrashLayout.IsInTrash(entry.TrashPath, folder), entry.TrashPath);
            Assert.Equal(file.Path, entry.OriginalPath);
            Assert.Equal(CleanupCandidateState.Deleted, (await h.ActiveCandidateAsync(item.Id))!.State);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_db_restore_no_candidate_executes_until_the_paused_run_is_discarded(DatabaseKind kind)
    {
        await using var h = await CleanupEndToEndHost.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "Old (2001)/Old (2001).mkv");
        var library = await h.CreateMovieLibraryAsync(root);
        var (item, file) = await h.MovieAsync("Old");
        h.Clock.Advance(TimeSpan.FromDays(40));
        var rule = await h.ArmedRuleAsync(library.Id, CleanupAction.DeleteFiles, graceDays: 7, OlderThan30Days());
        Assert.Equal(JobState.Succeeded, (await h.RunRuleAsync(rule.Id)).State);
        Assert.Equal(CleanupCandidateState.Pending, (await h.ActiveCandidateAsync(item.Id))!.State);

        await h.StopHostAsync();
        var archive = await BackupAsync(h.Db);
        await RestoreOkAsync(h.Db, archive);
        await h.StartHostAsync();
        // Die Schonfrist ist inzwischen um: ohne den angehaltenen Lauf würde der nächste Lauf löschen.
        h.Clock.Advance(TimeSpan.FromDays(8));

        CleanupRun paused;
        await using (var db = await h.ContextAsync())
        {
            paused = await db.CleanupRuns.AsNoTracking().SingleAsync(r => r.RuleId == rule.Id && r.State == CleanupRunState.Paused, Ct);
            Assert.Equal(CleanupPausedReason.Restore, paused.PausedReason);
            Assert.Equal(JobState.WaitingForApproval, (await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == paused.JobId, Ct)).State);
            Assert.True(await db.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.RestorePaused, Ct));
        }

        // Ein Regellauf landet beim wartenden Job (ein aktiver je Regel) und führt nichts aus.
        var manual = await h.EnqueueAsync(CleanupRunJobParameters.ForRule(rule.Id, CleanupRunTrigger.Manual));
        Assert.Equal((paused.JobId!.Value, false), (manual.JobId, manual.Created));
        Assert.True(File.Exists(file.Path));
        Assert.Equal(CleanupCandidateState.Pending, (await h.ActiveCandidateAsync(item.Id))!.State);

        var discard = await h.SendAsync(HttpMethod.Post, $"/cleanup/runs/{paused.Id}/discard");
        Assert.Equal(HttpStatusCode.OK, discard.StatusCode);
        Assert.Equal(CleanupCandidateState.Pending, (await h.ActiveCandidateAsync(item.Id))!.State);
        Assert.True(File.Exists(file.Path));

        var next = await h.RunRuleAsync(rule.Id);

        Assert.Equal(JobState.Succeeded, next.State);
        Assert.False(File.Exists(file.Path));
        Assert.Equal(CleanupCandidateState.Deleted, (await h.ActiveCandidateAsync(item.Id))!.State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restart_after_delete_episodefile_resumes_at_the_unmonitor_without_a_second_delete(DatabaseKind kind)
    {
        var h = await ArrDeleteHost.StartAsync(kind, postgres);
        await using var _ = h;
        var candidate = await h.CandidateAsync("s1e1", CleanupScope.Episode);
        // Die erneute Prüfung beim Fortsetzen soll treffen: Regel an der Bibliothek, Bedingung wahr (der Scan ist im Host aus,
        // das Item bleibt also nach dem DELETE ohne RemovedAt).
        await using (var db = await h.Host.ContextAsync())
        {
            var ruleId = await db.CleanupCandidateRules.Where(l => l.CandidateId == candidate).Select(l => l.RuleId).SingleAsync(Ct);
            await db.CleanupRules.Where(r => r.Id == ruleId).ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Conditions, CleanupConditions.Write(And(Leaf(CleanupConditionFields.SizeGb, CleanupConditionOps.Greater, 0))))
                .SetProperty(r => r.Schedule, CleanupEndToEndHost.NeverInTests), Ct);
            db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = ruleId, LibraryId = h.ShowLibrary });
            await db.SaveChangesAsync(Ct);
        }
        // Absturz nach dem DELETE der Episodendatei, bevor der Unmonitor-Schritt beginnt.
        var crashing = new CrashingAction(h.Action, (e, r) => r is null && e.Step == CleanupStep.FilesDeleted);
        await Assert.ThrowsAsync<IOException>(() => h.RunAsync(candidate, CleanupScope.Episode, crashing));
        Assert.Equal(["sonarr DELETE /api/v3/episodefile/411"], h.Writes());
        Assert.False(File.Exists(h.Files[411].Path));

        await h.RestartAsync();
        await h.Host.WaitForIdleAsync(JobKinds.CleanupRun);

        var row = await h.CandidateRowAsync(candidate);
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done), (row.State, row.Step));
        Assert.Equal(["sonarr DELETE /api/v3/episodefile/411", "sonarr PUT /api/v3/episode/monitor"], h.Writes());
        Assert.False((bool)h.Scenario.Episodes.Single(e => (int)e!["id"]! == 4101)!["monitored"]!);
        Assert.Empty(await h.DutiesAsync());
        Assert.Single(await h.AuditAsync(CleanupAuditAction.Unmonitored));
        await using (var db = await h.Host.ContextAsync())
        {
            var resumed = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.CleanupRun).ToListAsync(Ct);
            Assert.NotEmpty(resumed);
            Assert.All(resumed, j => Assert.Equal(JobState.Succeeded, j.State));
        }
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_real_run_against_recorded_arr_answers_deletes_only_files_and_never_sends_delete_files_true(DatabaseKind kind)
    {
        var h = await ArrDeleteHost.StartAsync(kind, postgres);
        await using var _ = h;
        await h.SetRemoveEntryAsync(h.RadarrId);
        await h.SetRemoveEntryAsync(h.SonarrId);
        var conditions = And(Leaf(CleanupConditionFields.SizeGb, CleanupConditionOps.Greater, 0));
        var movies = await ArmedRuleAsync(h, h.MovieLibrary, CleanupScope.Movie, conditions);
        var seasons = await ArmedRuleAsync(h, h.ShowLibrary, CleanupScope.Season, conditions);

        var movieJob = await h.Host.WaitForJobAsync((await EnqueueRunAsync(h, movies)).JobId);
        var seasonJob = await h.Host.WaitForJobAsync((await EnqueueRunAsync(h, seasons)).JobId);

        Assert.Equal((JobState.Succeeded, JobState.Succeeded), (movieJob.State, seasonJob.State));
        await using var db = await h.Host.ContextAsync();
        var candidates = await db.CleanupCandidates.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(3, candidates.Count);
        Assert.All(candidates, c => Assert.Equal(CleanupCandidateState.Deleted, c.State));
        Assert.All(h.Files.Values, f => Assert.False(File.Exists(f.Path), f.Path));
        var writes = h.Writes();
        // Staffeln: nur Episodendateien und Unmonitor, die Serie bleibt (sie hat noch eine Staffel-Liste in *arr).
        Assert.DoesNotContain(writes, w => w.StartsWith("sonarr DELETE /api/v3/series/", StringComparison.Ordinal));
        Assert.Contains("radarr DELETE /api/v3/moviefile/311", writes);
        Assert.Contains(writes, w => w.StartsWith("radarr DELETE /api/v3/movie/31?deleteFiles=false", StringComparison.Ordinal));
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_delete_arr_carries_out_without_answering_is_finished_by_the_retry_without_a_second_delete_request(DatabaseKind kind)
    {
        var h = await ArrDeleteHost.StartAsync(kind, postgres);
        await using var _ = h;
        var conditions = And(Leaf(CleanupConditionFields.SizeGb, CleanupConditionOps.Greater, 0));
        var movies = await ArmedRuleAsync(h, h.MovieLibrary, CleanupScope.Movie, conditions);
        var episodes = await ArmedRuleAsync(h, h.ShowLibrary, CleanupScope.Episode, conditions);
        h.Scenario.Intercept = r =>
        {
            if (r.Method != HttpMethod.Delete || r.Path is not ("/api/v3/moviefile/311" or "/api/v3/episodefile/411"))
                return null;
            using var lost = h.Scenario.Handle(r);
            throw new TaskCanceledException("Timeout after delete", new TimeoutException());
        };

        await h.Host.WaitForJobAsync((await EnqueueRunAsync(h, movies)).JobId);
        await h.Host.WaitForJobAsync((await EnqueueRunAsync(h, episodes)).JobId);

        var (movie, episode) = (await CandidateOfAsync(h, "movie"), await CandidateOfAsync(h, "s1e1"));
        foreach (var failed in new[] { movie, episode })
        {
            Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrUnavailable, CleanupStep.FilesDeleting, "[]", 1),
                (failed.State, failed.LastError, failed.Step, failed.FilesDeleted, failed.Attempts));
        }
        Assert.False(File.Exists(h.Files[311].Path));
        Assert.True(File.Exists(h.Files[312].Path));
        Assert.False(File.Exists(h.Files[411].Path));
        Assert.Single(h.Writes(), "radarr DELETE /api/v3/moviefile/311");
        Assert.Single(h.Writes(), "sonarr DELETE /api/v3/episodefile/411");
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
        Assert.Empty(await h.DutiesAsync());

        await using (var db = await h.Host.ContextAsync())
        {
            await db.CleanupCandidates.Where(c => c.State == CleanupCandidateState.Failed)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct);
        }
        h.Arr.Log.Clear();
        await h.Host.WaitForJobAsync((await EnqueueRunAsync(h, movies)).JobId);
        await h.Host.WaitForJobAsync((await EnqueueRunAsync(h, episodes)).JobId);

        Assert.Equal(["radarr DELETE /api/v3/moviefile/312", "radarr PUT /api/v3/movie/31?moveFiles=false", "sonarr PUT /api/v3/episode/monitor"], h.Writes());
        var (movieDone, episodeDone) = (await h.CandidateRowAsync(movie.Id), await h.CandidateRowAsync(episode.Id));
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done, (string?)null, 2, 4100000001L + 18200000002L),
            (movieDone.State, movieDone.Step, movieDone.LastError, movieDone.Attempts, movieDone.Bytes));
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done, (string?)null, 2, 1500000011L),
            (episodeDone.State, episodeDone.Step, episodeDone.LastError, episodeDone.Attempts, episodeDone.Bytes));
        Assert.Equal([(h.Files[311].FileId, (string?)null), (h.Files[312].FileId, "312")],
            CleanupFiles.Read(movieDone.FilesDeleted).Select(f => (f.MediaFileId, f.FileKey)));
        Assert.Equal([(h.Files[411].FileId, (string?)null)], CleanupFiles.Read(episodeDone.FilesDeleted).Select(f => (f.MediaFileId, f.FileKey)));
        Assert.False(File.Exists(h.Files[312].Path));
        Assert.False((bool)h.Scenario.Movies.Single(m => (int)m!["id"]! == 31)!["monitored"]!);
        Assert.False((bool)h.Scenario.Episodes.Single(e => (int)e!["id"]! == 4101)!["monitored"]!);
        Assert.Empty(await h.DutiesAsync());
        ArrD20.AssertNeverDeletesEntriesWithFiles(h.Arr.Log);
    }

    private static async Task<CleanupCandidate> CandidateOfAsync(ArrDeleteHost h, string item)
    {
        var itemId = h.Items[item];
        await using var db = await h.Host.ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.ItemId == itemId, Ct);
    }

    private static async Task<Guid> ArmedRuleAsync(ArrDeleteHost h, Guid libraryId, CleanupScope scope, CleanupConditionNode conditions)
    {
        var now = DateTimeOffset.UtcNow;
        var rule = new CleanupRule
        {
            Name = "arr " + scope, NameKey = "ARR " + scope, DryRun = false, ArmedAt = now, GraceDays = 0, Action = CleanupAction.DeleteViaManager, Scope = scope,
            Conditions = CleanupConditions.Write(conditions), Schedule = CleanupEndToEndHost.NeverInTests, CreatedAt = now, ChangedAt = now,
        };
        await using var db = await h.Host.ContextAsync();
        db.CleanupRules.Add(rule);
        db.CleanupRuleLibraries.Add(new CleanupRuleLibrary { RuleId = rule.Id, LibraryId = libraryId });
        await db.SaveChangesAsync(Ct);
        return rule.Id;
    }

    private static Task<JobEnqueueResult> EnqueueRunAsync(ArrDeleteHost h, Guid ruleId) =>
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IJobScheduler>(h.Host.Host.Services)
            .EnqueueAsync(CleanupRunJobParameters.ForRule(ruleId, CleanupRunTrigger.Manual), Ct);
}
