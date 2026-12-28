using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Actions.Trash;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Cleanup.Actions;

/// <summary>
/// Papierkorb (Plan <c>m4-actions</c>, DELETION_RULES §Aktionen und „Nach einem Restore“, D52, D54) auf beiden Providern:
/// Wiederherstellen über die API (Lock, belegter Pfad, manipulierter Pfad, Scan ohne <c>ReactivatedAt</c>) und
/// <c>trash-purge</c> (einzeln als Job, nächtlich mit Abgleich und Frist).
/// </summary>
public sealed class TrashTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Ein Film per <c>MoveToTrash</c> im Papierkorb.</summary>
    private static async Task<(ActionFixture F, TrashEntry Entry)> TrashedAsync(DatabaseKind kind, PostgresFixture postgres, string relative = "Film/a.mkv")
    {
        var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        var (itemId, _) = await f.AddMovieAsync("Film", (0, relative));
        Assert.True((await f.RunAsync(await f.ExecutingAsync(itemId))).Succeeded);
        // Wartet der Teil-Scan des Verschiebens noch, führt der Scheduler einen späteren Scan der Bibliothek in ihn zusammen:
        // dann gäbe es keinen eigenen Scan des Zurückholens zu prüfen.
        await f.Host.WaitForIdleAsync(JobKinds.Scan);
        return (f, Assert.Single(await f.TrashAsync()));
    }

    private static Task<HttpResponseMessage> RestoreAsync(ActionFixture f, Guid id) => f.Host.SendAsync(HttpMethod.Post, $"/cleanup/trash/{id}/restore");

    private static async Task<TrashEntry> EntryAsync(ActionFixture f, Guid id) => (await f.TrashAsync()).Single(e => e.Id == id);

    private static async Task<Job> PurgeAllAsync(ActionFixture f)
    {
        var job = await f.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.TrashPurge), Ct);
        return await f.Host.WaitForJobAsync(job.JobId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restore_while_the_trash_is_purged_answers_409_trash_busy(DatabaseKind kind)
    {
        var (f, entry) = await TrashedAsync(kind, postgres);
        await using var _ = f;
        await using (await f.Services.GetRequiredService<IJobLock>().AcquireAsync(JobLockKeys.Trash, Ct))
        {
            var response = await RestoreAsync(f, entry.Id);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(CleanupErrors.TrashBusy, await ItemHost.CodeAsync(response));
        }
        Assert.True(File.Exists(entry.TrashPath));
        Assert.Null((await EntryAsync(f, entry.Id)).RestoredAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restore_onto_an_occupied_path_answers_409_and_leaves_the_file_in_the_trash(DatabaseKind kind)
    {
        var (f, entry) = await TrashedAsync(kind, postgres);
        await using var _ = f;
        ActionFixture.Write(entry.OriginalPath, "downloaded again");

        var response = await RestoreAsync(f, entry.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal((CleanupErrors.TrashTargetExists, $"A file already lies at “{entry.OriginalPath}” and is not overwritten. Move or delete that file first."),
            (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString()));
        Assert.Equal("downloaded again", File.ReadAllText(entry.OriginalPath));
        Assert.Equal("FilmFilm/a.mkv", File.ReadAllText(entry.TrashPath));
        Assert.Null((await EntryAsync(f, entry.Id)).RestoredAt);
        await using var db = await f.ContextAsync();
        var notice = await db.AdminNotices.SingleAsync(n => n.Code == CleanupErrors.TrashTargetExists, Ct);
        Assert.Equal(entry.Id.ToString("D"), notice.Scope);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restore_moves_the_file_back_and_records_it(DatabaseKind kind)
    {
        var (f, entry) = await TrashedAsync(kind, postgres);
        await using var _ = f;

        var view = await f.Host.ReadAsync<TrashEntryView>(await RestoreAsync(f, entry.Id));

        Assert.NotNull(view.RestoredAt);
        Assert.Equal("FilmFilm/a.mkv", File.ReadAllText(entry.OriginalPath));
        Assert.False(File.Exists(entry.TrashPath));
        // Leere Schlüssel- und Datumsordner gehen mit, der Papierkorb selbst bleibt.
        Assert.False(Directory.Exists(Path.GetDirectoryName(Path.GetDirectoryName(entry.TrashPath))));
        Assert.True(Directory.Exists(TrashLayout.Root(f.Folders[0].Path)));
        Assert.NotNull((await EntryAsync(f, entry.Id)).RestoredAt);
        await using var db = await f.ContextAsync();
        var audit = await db.CleanupAuditEntries.SingleAsync(a => a.Action == CleanupAuditAction.TrashRestored, Ct);
        Assert.Equal((f.Host.AdminId, entry.Size), (audit.ActorId!.Value, audit.Bytes));
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((entry.Id.ToString("D"), entry.OriginalPath), ((string?)detail["trashEntryId"], (string?)detail["path"]));
        var scans = (await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan && j.TargetId == f.LibraryId).Select(j => j.Parameters).ToListAsync(Ct))
            .Select(p => JsonSerializer.Deserialize<ScanJobParameters>(p, JobJson.Options)!).ToList();
        // Teil-Scan des Ordners ohne DeletedFileIds (die Rückkehr erkennt der Scanner an RestoredAt).
        Assert.Contains(scans, p => p.Folders is [var folder] && folder == Path.GetDirectoryName(entry.OriginalPath) && p.DeletedFileIds is null);

        var again = await RestoreAsync(f, entry.Id);
        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.TrashDone), (again.StatusCode, await ItemHost.CodeAsync(again)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restore_refuses_a_manipulated_trash_path_and_an_unknown_entry(DatabaseKind kind)
    {
        var (f, entry) = await TrashedAsync(kind, postgres);
        await using var _ = f;
        var outside = Path.Combine(f.Host.Folder("outside"), "secret.mkv");
        ActionFixture.Write(outside, "secret");
        await using (var db = await f.ContextAsync())
        {
            var row = await db.TrashEntries.SingleAsync(e => e.Id == entry.Id, Ct);
            row.TrashPath = TrashLayout.Root(f.Folders[0].Path) + "/../../outside/secret.mkv";
            await db.SaveChangesAsync(Ct);
        }

        var response = await RestoreAsync(f, entry.Id);
        var unknown = await RestoreAsync(f, Guid.CreateVersion7());

        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.PathOutside), (response.StatusCode, await ItemHost.CodeAsync(response)));
        Assert.True(File.Exists(outside));
        Assert.False(File.Exists(entry.OriginalPath));
        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.TrashNotFound), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_of_an_entry_answers_202_and_the_job_purges_it(DatabaseKind kind)
    {
        var (f, entry) = await TrashedAsync(kind, postgres);
        await using var _ = f;

        var accepted = await f.Host.ReadAsync<JobEnqueueResult>(await f.Host.SendAsync(HttpMethod.Delete, $"/cleanup/trash/{entry.Id}"), HttpStatusCode.Accepted);
        var job = await f.Host.WaitForJobAsync(accepted.JobId);

        Assert.Equal((JobKinds.TrashPurge, JobTargetTypes.TrashEntry, (Guid?)entry.Id), (job.Kind, job.TargetType, job.TargetId));
        Assert.False(File.Exists(entry.TrashPath));
        Assert.NotNull((await EntryAsync(f, entry.Id)).PurgedAt);
        await using (var db = await f.ContextAsync())
        {
            var audit = await db.CleanupAuditEntries.SingleAsync(a => a.Action == CleanupAuditAction.TrashPurged, Ct);
            Assert.Equal((entry.Size, entry.TrashPath), (audit.Bytes, (string?)JsonNode.Parse(audit.Detail)!["path"]));
        }
        var again = await f.Host.SendAsync(HttpMethod.Delete, $"/cleanup/trash/{entry.Id}");
        Assert.Equal((HttpStatusCode.Conflict, CleanupErrors.TrashDone), (again.StatusCode, await ItemHost.CodeAsync(again)));
        var unknown = await f.Host.SendAsync(HttpMethod.Delete, $"/cleanup/trash/{Guid.CreateVersion7()}");
        Assert.Equal((HttpStatusCode.NotFound, CleanupErrors.TrashNotFound), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Nightly_purge_marks_entries_without_file_and_reports_files_without_entry(DatabaseKind kind)
    {
        var (f, entry) = await TrashedAsync(kind, postgres);
        await using var _ = f;
        File.Delete(entry.TrashPath);
        var stray = TrashLayout.Root(f.Folders[0].Path) + "/2026-01-01/unknown/stray.mkv";
        ActionFixture.Write(stray, "stray");

        var job = await PurgeAllAsync(f);

        Assert.NotNull((await EntryAsync(f, entry.Id)).PurgedAt);
        Assert.True(File.Exists(stray));
        await using var db = await f.ContextAsync();
        var notice = await db.AdminNotices.SingleAsync(n => n.Code == CleanupErrors.TrashOrphaned, Ct);
        Assert.Equal(f.Folders[0].Id.ToString("D"), notice.Scope);
        Assert.Contains(stray, notice.Message, StringComparison.Ordinal);
        Assert.StartsWith("1 file(s)", notice.Message, StringComparison.Ordinal);
        var result = JobResults.Read(job.Result)!;
        Assert.Equal((1L, 1L, 0L), (result["missing"], result["orphaned"], result["purged"]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Nightly_purge_deletes_only_entries_past_the_retention(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        var (oldItem, _) = await f.AddMovieAsync("Old", (0, "Old/old.mkv"));
        var (newItem, _) = await f.AddMovieAsync("New", (0, "New/new.mkv"));
        Assert.True((await f.RunAsync(await f.ExecutingAsync(oldItem))).Succeeded);
        Assert.True((await f.RunAsync(await f.ExecutingAsync(newItem))).Succeeded);
        var entries = await f.TrashAsync();
        var old = entries.Single(e => e.Title == "Old");
        var fresh = entries.Single(e => e.Title == "New");
        // Standardfrist 30 Tage: 31 Tage alt ist fällig, 29 nicht.
        await using (var db = await f.ContextAsync())
        {
            (await db.TrashEntries.SingleAsync(e => e.Id == old.Id, Ct)).DeletedAt = DateTimeOffset.UtcNow.AddDays(-31);
            (await db.TrashEntries.SingleAsync(e => e.Id == fresh.Id, Ct)).DeletedAt = DateTimeOffset.UtcNow.AddDays(-29);
            await db.SaveChangesAsync(Ct);
        }

        await PurgeAllAsync(f);

        Assert.False(File.Exists(old.TrashPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(old.TrashPath)));
        Assert.True(File.Exists(fresh.TrashPath));
        Assert.NotNull((await EntryAsync(f, old.Id)).PurgedAt);
        Assert.Null((await EntryAsync(f, fresh.Id)).PurgedAt);
        await using var check = await f.ContextAsync();
        Assert.False(await check.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.TrashOrphaned, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Nightly_purge_leaves_the_entries_of_a_missing_folder_alone(DatabaseKind kind)
    {
        var (f, entry) = await TrashedAsync(kind, postgres);
        await using var _ = f;
        await using (var db = await f.ContextAsync())
        {
            (await db.TrashEntries.SingleAsync(e => e.Id == entry.Id, Ct)).DeletedAt = DateTimeOffset.UtcNow.AddDays(-100);
            await db.SaveChangesAsync(Ct);
        }
        var unmounted = f.Folders[0].Path + "-unmounted";
        Directory.Move(f.Folders[0].Path, unmounted);

        var job = await PurgeAllAsync(f);

        Assert.Null((await EntryAsync(f, entry.Id)).PurgedAt);
        Assert.Equal(1L, JobResults.Read(job.Result)!["skipped-folders"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restore_brings_the_item_back_with_the_scan_and_without_reactivation(DatabaseKind kind)
    {
        // Echter Scanner (ScanHarness): verschieben → Teil-Scan entfernt das Item, zurückholen → Scan hebt RemovedAt ohne ReactivatedAt auf.
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var path = ScanHarness.Write(root, "Solo (2011)/Solo (2011).mkv");
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        var services = h.Host.Services;
        Guid itemId;
        await using (var db = await h.ContextAsync())
            itemId = await db.Items.Where(i => i.LibraryId == library.Id).Select(i => i.Id).SingleAsync(Ct);
        var rule = new CleanupRule
        {
            Name = "Old", NameKey = "OLD", DryRun = false, GraceDays = 0, Action = CleanupAction.MoveToTrash, Scope = CleanupScope.Movie,
            CreatedAt = h.Time.GetUtcNow(), ChangedAt = h.Time.GetUtcNow(),
        };
        var run = new CleanupRun { RuleId = rule.Id, StartedAt = h.Time.GetUtcNow() };
        var candidates = services.GetRequiredService<ICleanupCandidates>();
        Guid candidateId;
        await using (var db = await h.ContextAsync())
        {
            db.AddRange(rule, run);
            await db.SaveChangesAsync(Ct);
            await candidates.CreateOrMergeAsync(db, rule, [new CleanupMatch(itemId, null, library.Id, "Solo", 1, [], [])], h.Time.GetUtcNow(), Ct);
            await db.SaveChangesAsync(Ct);
            candidateId = await db.CleanupCandidates.Select(c => c.Id).SingleAsync(Ct);
            await candidates.BeginExecutingAsync(db, candidateId, run.Id, h.Time.GetUtcNow(), Ct);
            await db.SaveChangesAsync(Ct);
        }
        var action = services.GetRequiredService<CleanupActionRegistry>().For(CleanupAction.MoveToTrash);
        var execution = new CleanupExecution(candidateId, itemId, null, library.Id, CleanupScope.Movie, CleanupStep.None, []);
        Assert.True((await services.GetRequiredService<CleanupStepLoop>().ExecuteAsync(action, execution, await action.PrepareAsync(execution, Ct), Ct)).Succeeded);
        await h.ScanAsync(library.Id);
        await using (var db = await h.ContextAsync())
            Assert.NotNull((await db.Items.SingleAsync(i => i.Id == itemId, Ct)).RemovedAt);

        h.Time.Advance(TimeSpan.FromHours(1));
        Guid entryId;
        var admin = new User { Name = "admin", NameKey = "ADMIN", Role = UserRole.Admin, CreatedAt = h.Time.GetUtcNow() };
        await using (var db = await h.ContextAsync())
        {
            entryId = await db.TrashEntries.Select(e => e.Id).SingleAsync(Ct);
            db.Users.Add(admin);
            await db.SaveChangesAsync(Ct);
        }
        var restored = await services.GetRequiredService<TrashService>().RestoreAsync(entryId, admin.Id, Ct);
        Assert.Equal(StatusCodes.Status200OK, restored.Status);
        Assert.True(File.Exists(path));
        await h.ScanAsync(library.Id);

        await using var check = await h.ContextAsync();
        var item = await check.Items.SingleAsync(i => i.Id == itemId, Ct);
        Assert.Equal(((DateTimeOffset?)null, (DateTimeOffset?)null), (item.RemovedAt, item.ReactivatedAt));
    }
}
