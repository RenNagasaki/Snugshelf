using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.IntegrationTests.Arr;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// Schritt-Schleife <see cref="CleanupStepLoop"/> (M4 Welle 0b der Welle 1, Review B-2, N-7) auf beiden Providern, mit einer
/// geskripteten Aktion: was ein Schritt meldet (Dateien, Unmonitor-Pflicht, Papierkorb-Zeilen), steht nach dem Schritt in der DB,
/// ein Abbruch lässt den Kandidaten beim gespeicherten Schritt, und die Fortsetzung beginnt dort.
/// </summary>
public sealed class CleanupStepLoopTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Aktion, deren Schritte der Test vorgibt; merkt sich, mit welchem Stand sie aufgerufen wurde.</summary>
    private sealed class ScriptedAction(CleanupAction action, params Func<CleanupExecution, Task<CleanupStepResult>>[] steps) : ICleanupAction
    {
        private int _next;

        public List<(CleanupStep Step, int Files)> Calls { get; } = [];

        public CleanupAction Action => action;

        public IReadOnlyList<string> StepLockKeys { get; init; } = [];

        public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken) => Task.FromResult(new CleanupPlan([], 0));

        public Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
        {
            Calls.Add((execution.Step, execution.FilesDeleted.Count));
            return steps[_next++](execution);
        }
    }

    private sealed record Fixture(ItemHost Host, Guid LibraryId, Guid FolderId, Guid ItemId, Guid FileId, string FilePath, Guid CandidateId)
    {
        public CleanupStepLoop Loop => Host.Host.Services.GetRequiredService<CleanupStepLoop>();

        public CleanupExecution Execution(CleanupStep step = CleanupStep.None, IReadOnlyList<CleanupDeletedFile>? files = null) =>
            new(CandidateId, ItemId, null, LibraryId, CleanupScope.Movie, step, files ?? []);

        public CleanupDeletedFile File => new(FileId, FilePath, 1, "201");
    }

    private static async Task<Fixture> StartAsync(DatabaseKind kind, PostgresFixture postgres, CleanupAction action)
    {
        var host = await ItemHost.StartAsync(kind, postgres);
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        var path = Path.Combine(folder, "film.mkv");
        await host.WaitForIdleAsync(JobKinds.Scan);
        var item = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Film", file: path);
        var rule = new CleanupRule
        {
            Name = "Old", NameKey = User.NormalizeName("Old"), DryRun = false, GraceDays = 0, Action = action, Scope = CleanupScope.Movie,
            CreatedAt = T0, ChangedAt = T0,
        };
        var run = new CleanupRun { RuleId = rule.Id, StartedAt = T0 };
        var candidates = host.Host.Services.GetRequiredService<ICleanupCandidates>();
        Guid candidateId, folderId, fileId;
        await using (var db = await host.ContextAsync())
        {
            db.AddRange(rule, run);
            await db.SaveChangesAsync(Ct);
            await candidates.CreateOrMergeAsync(db, rule, [new CleanupMatch(item.Id, null, library.Id, "Film", 1000, [], [])], T0, Ct);
            await db.SaveChangesAsync(Ct);
            candidateId = await db.CleanupCandidates.Select(c => c.Id).SingleAsync(Ct);
            await candidates.BeginExecutingAsync(db, candidateId, run.Id, T0, Ct);
            await db.SaveChangesAsync(Ct);
            folderId = await db.LibraryFolders.Where(f => f.LibraryId == library.Id).Select(f => f.Id).SingleAsync(Ct);
            fileId = await db.MediaFiles.Where(f => f.Path == path).Select(f => f.Id).SingleAsync(Ct);
        }
        return new Fixture(host, library.Id, folderId, item.Id, fileId, path, candidateId);
    }

    private static async Task<ExternalService> AddArrAsync(ItemHost host)
    {
        var arr = ArrRows.Service(ArrKind.Radarr, "radarr", "http://radarr:7878", T0);
        await using var db = await host.ContextAsync();
        db.ExternalServices.Add(arr);
        await db.SaveChangesAsync(Ct);
        return arr;
    }

    private static async Task<List<ScanJobParameters>> ScanJobsAsync(ItemHost host, Guid libraryId)
    {
        await using var db = await host.ContextAsync();
        var rows = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan && j.TargetId == libraryId).Select(j => j.Parameters).ToListAsync(Ct);
        // Nur die Teil-Scans der Schleife, nicht der erste Scan der neuen Bibliothek.
        return [.. rows.Select(p => JsonSerializer.Deserialize<ScanJobParameters>(p, JobJson.Options)!).Where(p => p.DeletedFileIds is { Count: > 0 })];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_step_records_files_duty_and_completion_in_its_own_transaction(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres, CleanupAction.DeleteViaManager);
        await using var host = f.Host;
        var arr = await AddArrAsync(host);
        int dutiesSeenInStep2 = -1;
        var deletedEvents = new List<FilesDeleted>();
        using var subscription = host.Host.Services.GetRequiredService<IEventBus>().Subscribe<FilesDeleted>(e => deletedEvents.Add(e));
        var action = new ScriptedAction(CleanupAction.DeleteViaManager,
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleted, [f.File])
            {
                Unmonitor = [ArrRows.Unmonitor(arr.Id, ArrUnmonitorKind.Movie, "{\"movieId\":21}")],
            }),
            async _ =>
            {
                await using var db = await host.ContextAsync();
                dutiesSeenInStep2 = await db.ExternalPendingActions.CountAsync(a => a.CandidateId == f.CandidateId, Ct);
                return new CleanupStepResult(CleanupStep.Unmonitored, []) { UnmonitoredInstances = [arr.Id] };
            },
            _ => Task.FromResult(CleanupStepResult.Done));

        var result = await f.Loop.ExecuteAsync(action, f.Execution(), new CleanupPlan([], 4321), Ct);

        Assert.True(result.Succeeded);
        Assert.Equal([f.FileId], result.FilesDeleted.Select(d => d.MediaFileId));
        Assert.Equal([(CleanupStep.None, 0), (CleanupStep.FilesDeleted, 1), (CleanupStep.Unmonitored, 1)], action.Calls);
        Assert.Equal(1, dutiesSeenInStep2);
        await using var check = await host.ContextAsync();
        var candidate = await check.CleanupCandidates.SingleAsync(c => c.Id == f.CandidateId, Ct);
        // Bytes aus den gelöschten Dateien, nicht aus dem Plan (Re-Review R-M2).
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done, 1L), (candidate.State, candidate.Step, candidate.Bytes));
        Assert.Equal([f.FileId], CleanupFiles.Read(candidate.FilesDeleted).Select(d => d.MediaFileId));
        Assert.False(await check.ExternalPendingActions.AnyAsync(Ct));
        var audit = await check.CleanupAuditEntries.SingleAsync(a => a.Action == CleanupAuditAction.DeletedViaArr, Ct);
        Assert.Equal(1, audit.Bytes);
        // Unmonitor im Schritt: genau ein Audit mit Instanz und Art (Re-Review R-B2).
        var unmonitored = await check.CleanupAuditEntries.SingleAsync(a => a.Action == CleanupAuditAction.Unmonitored, Ct);
        Assert.Equal((f.CandidateId, f.ItemId), (unmonitored.CandidateId, unmonitored.ItemId));
        var detail = JsonNode.Parse(unmonitored.Detail)!;
        Assert.Equal((arr.Id.ToString("D"), "Movie"), ((string?)detail["arrInstanceId"], (string?)detail["kind"]));
        var scan = Assert.Single(await ScanJobsAsync(host, f.LibraryId));
        Assert.Equal([f.FileId], scan.DeletedFileIds!);
        Assert.Equal(ScanTriggers.Cleanup, scan.Trigger);
        Assert.Equal([Path.GetDirectoryName(f.FilePath)!], scan.Folders);
        Assert.Equal([f.FileId], Assert.Single(deletedEvents).MediaFileIds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_aborted_step_leaves_the_saved_step_and_the_next_run_resumes_there(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        await using var host = f.Host;
        var crashing = new ScriptedAction(CleanupAction.DeleteFiles,
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleted, [f.File])),
            _ => throw new IOException("power cut"));

        await Assert.ThrowsAsync<IOException>(() => f.Loop.ExecuteAsync(crashing, f.Execution(), new CleanupPlan([], 1), Ct));

        CleanupCandidate saved;
        await using (var db = await host.ContextAsync())
            saved = await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.Id == f.CandidateId, Ct);
        Assert.Equal((CleanupCandidateState.Executing, CleanupStep.FilesDeleted), (saved.State, saved.Step));
        Assert.Single(await ScanJobsAsync(host, f.LibraryId));

        var second = new CleanupDeletedFile(Guid.CreateVersion7(), Path.Combine(Path.GetDirectoryName(f.FilePath)!, "film.srt"), 5);
        var resumed = new ScriptedAction(CleanupAction.DeleteFiles, _ => Task.FromResult(new CleanupStepResult(CleanupStep.Done, [second])));
        var result = await f.Loop.ExecuteAsync(resumed, f.Execution(saved.Step, CleanupFiles.Read(saved.FilesDeleted)), new CleanupPlan([], 1), Ct);

        Assert.True(result.Succeeded);
        Assert.Equal([(CleanupStep.FilesDeleted, 1)], resumed.Calls);
        await using var check = await host.ContextAsync();
        var done = await check.CleanupCandidates.SingleAsync(c => c.Id == f.CandidateId, Ct);
        Assert.Equal((CleanupCandidateState.Deleted, 6L), (done.State, done.Bytes));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_step_whose_files_would_outgrow_the_column_fails_as_mismatch_before_the_write(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres, CleanupAction.DeleteViaManager);
        await using var host = f.Host;
        var huge = new CleanupDeletedFile(Guid.CreateVersion7(), "/" + new string('p', CleanupCandidate.MaxFilesDeletedLength), 1, "202");
        var action = new ScriptedAction(CleanupAction.DeleteViaManager,
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleting, [f.File])),
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleted, [huge])));

        var result = await f.Loop.ExecuteAsync(action, f.Execution(), new CleanupPlan([], 2), Ct);

        Assert.Equal((false, CleanupErrors.ArrMismatch), (result.Succeeded, result.FailedCode));
        Assert.Equal([f.File], result.FilesDeleted);
        await using var check = await host.ContextAsync();
        var candidate = await check.CleanupCandidates.SingleAsync(c => c.Id == f.CandidateId, Ct);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.ArrMismatch, CleanupFiles.Write([f.File])),
            (candidate.State, candidate.LastError, candidate.FilesDeleted));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failing_step_keeps_what_it_moved_and_ends_failed(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        await using var host = f.Host;
        var trashPath = Path.Combine(Path.GetDirectoryName(f.FilePath)!, ".snugshelf-trash", "2026-11-01", "film.mkv");
        var action = new ScriptedAction(CleanupAction.MoveToTrash,
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleting, [f.File])
            {
                TrashEntries = [new TrashEntry
                {
                    LibraryFolderId = f.FolderId, MediaFileId = f.FileId, Title = "Film", OriginalPath = f.FilePath, TrashPath = trashPath,
                    Size = 1, DeletedAt = T0,
                }],
            }),
            _ => Task.FromResult(CleanupStepResult.Fail(CleanupErrors.FileAccessDenied, "EACCES")));

        var result = await f.Loop.ExecuteAsync(action, f.Execution(), new CleanupPlan([], 1), Ct);

        Assert.Equal((false, CleanupErrors.FileAccessDenied), (result.Succeeded, result.FailedCode));
        await using var check = await host.ContextAsync();
        var candidate = await check.CleanupCandidates.SingleAsync(c => c.Id == f.CandidateId, Ct);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.FileAccessDenied), (candidate.State, candidate.LastError));
        Assert.Equal([f.FileId], CleanupFiles.Read(candidate.FilesDeleted).Select(d => d.MediaFileId));
        var entry = await check.TrashEntries.SingleAsync(Ct);
        Assert.Equal((f.CandidateId, f.ItemId, trashPath), (entry.CandidateId, entry.ItemId, entry.TrashPath));
        Assert.True(await check.CleanupAuditEntries.AnyAsync(a => a.Action == CleanupAuditAction.Failed && a.CandidateId == f.CandidateId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_plan_fails_the_candidate_without_calling_the_action(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres, CleanupAction.DeleteViaManager);
        await using var host = f.Host;
        var action = new ScriptedAction(CleanupAction.DeleteViaManager);

        var result = await f.Loop.ExecuteAsync(action, f.Execution(), CleanupPlan.Fail(CleanupErrors.ArrMismatch, "size differs"), Ct);

        Assert.Equal((false, CleanupErrors.ArrMismatch), (result.Succeeded, result.FailedCode));
        Assert.Empty(action.Calls);
        await using var check = await host.ContextAsync();
        Assert.Equal(CleanupErrors.ArrMismatch, (await check.CleanupCandidates.SingleAsync(c => c.Id == f.CandidateId, Ct)).LastError);
        Assert.Empty(await ScanJobsAsync(host, f.LibraryId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_step_that_does_not_advance_stops_the_loop(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        await using var host = f.Host;
        var action = new ScriptedAction(CleanupAction.DeleteFiles,
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.Verified, [])),
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.Verified, [])));

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Loop.ExecuteAsync(action, f.Execution(), new CleanupPlan([], 1), Ct));

        Assert.Equal(2, action.Calls.Count);
        await using var check = await host.ContextAsync();
        Assert.Equal(CleanupStep.Verified, (await check.CleanupCandidates.SingleAsync(c => c.Id == f.CandidateId, Ct)).Step);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Shutdown_after_the_side_effect_still_stores_files_and_duty(DatabaseKind kind)
    {
        // Re-Review R-B1: Der Token bricht ab, nachdem *arr die Datei gelöscht hat; der Schritt muss trotzdem gespeichert sein.
        var f = await StartAsync(kind, postgres, CleanupAction.DeleteViaManager);
        await using var host = f.Host;
        var arr = await AddArrAsync(host);
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var action = new ScriptedAction(CleanupAction.DeleteViaManager, async _ =>
        {
            await shutdown.CancelAsync();
            return new CleanupStepResult(CleanupStep.FilesDeleted, [f.File])
            {
                Unmonitor = [ArrRows.Unmonitor(arr.Id, ArrUnmonitorKind.Movie, "{\"movieId\":21}")],
            };
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Loop.ExecuteAsync(action, f.Execution(), new CleanupPlan([], 1), shutdown.Token));

        await using var check = await host.ContextAsync();
        var candidate = await check.CleanupCandidates.SingleAsync(c => c.Id == f.CandidateId, Ct);
        Assert.Equal((CleanupCandidateState.Executing, CleanupStep.FilesDeleted), (candidate.State, candidate.Step));
        Assert.Equal([f.FileId], CleanupFiles.Read(candidate.FilesDeleted).Select(d => d.MediaFileId));
        Assert.Equal(f.CandidateId, (await check.ExternalPendingActions.SingleAsync(Ct)).CandidateId);
        Assert.Single(await ScanJobsAsync(host, f.LibraryId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reporting_the_same_files_again_in_the_same_step_is_no_progress(DatabaseKind kind)
    {
        // Re-Review R-M1: schon bekannte Dateien zählen nicht als Fortschritt.
        var f = await StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        await using var host = f.Host;
        var action = new ScriptedAction(CleanupAction.DeleteFiles,
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleting, [f.File])),
            _ => Task.FromResult(new CleanupStepResult(CleanupStep.FilesDeleting, [f.File])));

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Loop.ExecuteAsync(action, f.Execution(), new CleanupPlan([], 1), Ct));

        Assert.Equal([(CleanupStep.None, 0), (CleanupStep.FilesDeleting, 1)], action.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Step_locks_of_the_action_are_held_during_the_step_and_released_after(DatabaseKind kind)
    {
        // Re-Review R-H5: MoveToTrash meldet trash, die Schleife hält ihn über Schritt und Commit.
        var f = await StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        await using var host = f.Host;
        var locks = host.Host.Services.GetRequiredService<IJobLock>();
        bool? freeDuringStep = null;
        var action = new ScriptedAction(CleanupAction.MoveToTrash, async _ =>
        {
            await using var probe = await locks.TryAcquireAsync(JobLockKeys.Trash, Ct);
            freeDuringStep = probe is not null;
            return CleanupStepResult.Done;
        })
        { StepLockKeys = [JobLockKeys.Trash] };

        Assert.True((await f.Loop.ExecuteAsync(action, f.Execution(), new CleanupPlan([], 1), Ct)).Succeeded);

        Assert.False(freeDuringStep);
        await using var after = await locks.TryAcquireAsync(JobLockKeys.Trash, Ct);
        Assert.NotNull(after);
    }
}
