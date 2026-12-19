using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.IntegrationTests.Arr;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// Daten der Lösch-Regeln (M4 Welle 0a, D105, D106): partielle Unique-Indexe, harte Löschung und <c>library-delete</c>
/// ohne FK-Fehler, Ordner-Entfernung, Zusammenführen, Löschen eines Users und die Aufbewahrung samt
/// <c>media-version-tombstones</c>. Auf beiden Providern.
/// </summary>
public sealed class CleanupDataTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed record Fixture(ItemHost Host, Guid LibraryId, Guid FolderId, string Folder);

    private static async Task<Fixture> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        // Candidate stamps come from the context clock (D157): pin it to T0, the time the tests pass as "now".
        var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<TimeProvider>(new FakeTimeProvider(T0)));
        var folder = host.Folder("movies");
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, folder);
        await using var db = await host.ContextAsync();
        var folderId = await db.LibraryFolders.Where(f => f.LibraryId == library.Id).Select(f => f.Id).SingleAsync(Ct);
        return new Fixture(host, library.Id, folderId, folder);
    }

    private static CleanupRule Rule(string name, bool armed = true, CleanupUserSet userSet = CleanupUserSet.Automatic) => new()
    {
        Name = name, NameKey = User.NormalizeName(name), DryRun = !armed, ArmedAt = armed ? T0 : null, UserSet = userSet,
        Scope = CleanupScope.Movie, Action = CleanupAction.DeleteFiles, CreatedAt = T0, ChangedAt = T0,
    };

    private static CleanupCandidate Candidate(Fixture f, Guid itemId, CleanupCandidateState state = CleanupCandidateState.Pending,
        DateTimeOffset? deleteAt = null, Guid? versionId = null) => new()
    {
        ItemId = itemId, MediaVersionId = versionId, LibraryId = f.LibraryId, State = state, DeleteAt = deleteAt ?? T0.AddDays(7),
        Action = CleanupAction.DeleteFiles, CreatedAt = T0, ChangedAt = T0,
    };

    private static KeepMark Keep(Guid itemId, Guid userId, bool locked = false) =>
        new() { ItemId = itemId, UserId = userId, Locked = locked, CreatedAt = T0 };

    private static TrashEntry Trash(Guid folderId, Guid? candidateId = null) => new()
    {
        LibraryFolderId = folderId, CandidateId = candidateId, OriginalPath = "/m/a.mkv", TrashPath = "/m/.snugshelf-trash/2026-11-01/a.mkv",
        Size = 1, DeletedAt = T0,
    };

    private static async Task<Guid> ArrInstanceAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var arr = ArrRows.Service(ArrKind.Radarr, "radarr", "http://radarr:7878", T0);
        db.ExternalServices.Add(arr);
        await db.SaveChangesAsync(Ct);
        return arr.Id;
    }

    private static async Task SaveAsync(ItemHost host, params object[] rows)
    {
        await using var db = await host.ContextAsync();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<Guid> VersionAsync(ItemHost host, Guid itemId)
    {
        await using var db = await host.ContextAsync();
        return await db.MediaVersions.Where(v => v.ItemId == itemId).Select(v => v.Id).SingleAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Partial_unique_indexes_hold_in_the_database(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        var version = await VersionAsync(host, movie.Id);
        var user = await host.AddUserAsync();
        var rule = Rule("Old movies");
        await SaveAsync(host, rule,
            Candidate(f, movie.Id, CleanupCandidateState.Released), Candidate(f, movie.Id),
            Candidate(f, movie.Id, versionId: version),
            Keep(movie.Id, user), Keep(movie.Id, host.AdminId), Keep(movie.Id, host.AdminId, locked: true),
            new CleanupRun { RuleId = rule.Id, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Limits, StartedAt = T0 },
            new CleanupRun { RuleId = rule.Id, State = CleanupRunState.Succeeded, StartedAt = T0, FinishedAt = T0 });

        await Fails(Candidate(f, movie.Id, CleanupCandidateState.Executing));
        await Fails(Candidate(f, movie.Id, versionId: version));
        await Fails(Keep(movie.Id, user));
        await Fails(Keep(movie.Id, user, locked: true));
        await Fails(new CleanupRun { RuleId = rule.Id, State = CleanupRunState.Paused, StartedAt = T0 });

        async Task Fails(object row)
        {
            await using var db = await host.ContextAsync();
            db.Add(row);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_refuses_admin_protection_on_a_child_and_keeps_open_unmonitors(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var purger = host.Host.Services.GetRequiredService<IItemPurger>();
        var show = await host.AddItemAsync(f.LibraryId, VideoKinds.Show, "Show", removedAt: T0);
        var season = await host.AddItemAsync(f.LibraryId, VideoKinds.Season, "Season 1", show.Id, index: 1, removedAt: T0);
        var episode = await host.AddItemAsync(f.LibraryId, VideoKinds.Episode, "Pilot", season.Id, Path.Combine(f.Folder, "p.mkv"), 1, removedAt: T0);
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"), removedAt: T0);
        var arr = await ArrInstanceAsync(host);
        var executing = Candidate(f, movie.Id, CleanupCandidateState.Executing);
        var audit = new CleanupAuditEntry { CandidateId = executing.Id, Action = CleanupAuditAction.Deleted, At = T0 };
        var pending = new ExternalPendingAction { ServiceId = arr, ActionKind = ArrActionKinds.UnmonitorMovie, CandidateId = executing.Id, CreatedAt = T0 };
        var rule = Rule("Old movies");
        await SaveAsync(host, rule, Keep(episode.Id, host.AdminId, locked: true), executing, audit, pending, Trash(f.FolderId, executing.Id),
            Keep(movie.Id, host.AdminId), new CleanupCandidateRule { CandidateId = executing.Id, RuleId = rule.Id });

        Assert.Equal(CleanupDataErrors.ItemProtected, (await purger.CheckItemAsync(show.Id, Ct))?.Code);
        Assert.Equal(CleanupDataErrors.ItemProtected, (await purger.PurgeItemAsync(show.Id, host.AdminId, Ct)).Refusal?.Code);

        var result = await purger.PurgeItemAsync(movie.Id, host.AdminId, Ct);
        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.Equal(1, result.Counters["cleanup.candidates"]);
        Assert.Equal(1, result.Counters["cleanup.keepMarks"]);
        await using var db = await host.ContextAsync();
        Assert.False(await db.CleanupCandidates.AnyAsync(Ct));
        Assert.False(await db.CleanupCandidateRules.AnyAsync(Ct));
        Assert.Null((await db.CleanupAuditEntries.SingleAsync(Ct)).CandidateId);
        Assert.Null((await db.TrashEntries.SingleAsync(Ct)).CandidateId);
        var kept = await db.ExternalPendingActions.SingleAsync(Ct);
        Assert.Null(kept.CandidateId);
        Assert.True(await db.KeepMarks.AnyAsync(k => k.ItemId == episode.Id && k.Locked, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_runs_through_and_puts_rules_without_library_into_dry_run(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var purger = host.Host.Services.GetRequiredService<IItemPurger>();
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        var arr = await ArrInstanceAsync(host);
        var only = Rule("Only this");
        var both = Rule("Both");
        var candidate = Candidate(f, movie.Id, CleanupCandidateState.Executing);
        await SaveAsync(host, only, both,
            new CleanupRuleLibrary { RuleId = only.Id, LibraryId = f.LibraryId },
            new CleanupRuleLibrary { RuleId = both.Id, LibraryId = f.LibraryId },
            new CleanupRuleLibrary { RuleId = both.Id, LibraryId = other.Id },
            Keep(movie.Id, host.AdminId, locked: true), candidate, Trash(f.FolderId, candidate.Id),
            new ExternalPendingAction { ServiceId = arr, ActionKind = ArrActionKinds.UnmonitorMovie, LibraryId = f.LibraryId, CandidateId = candidate.Id, CreatedAt = T0 });
        await using (var db = await host.ContextAsync())
            await db.Libraries.Where(l => l.Id == f.LibraryId).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, T0), Ct);

        var result = await purger.DeleteLibraryAsync(f.LibraryId, _ => { }, Ct);
        Assert.True(result.Succeeded, result.Refusal?.Code);

        await using var check = await host.ContextAsync();
        Assert.False(await check.Libraries.AnyAsync(l => l.Id == f.LibraryId, Ct));
        Assert.False(await check.KeepMarks.AnyAsync(Ct));
        Assert.False(await check.CleanupCandidates.AnyAsync(Ct));
        Assert.False(await check.TrashEntries.AnyAsync(Ct));
        var pending = await check.ExternalPendingActions.SingleAsync(Ct);
        Assert.Null(pending.LibraryId);
        Assert.Null(pending.CandidateId);
        var reset = await check.CleanupRules.SingleAsync(r => r.Id == only.Id, Ct);
        Assert.True(reset.DryRun);
        Assert.Equal(CleanupDryRunReasons.NoLibrary, reset.DryRunReason);
        Assert.False((await check.CleanupRules.SingleAsync(r => r.Id == both.Id, Ct)).DryRun);
        Assert.True(await check.AdminNotices.AnyAsync(n => n.Code == CleanupDryRunReasons.NoLibrary, Ct));
        Assert.True(await check.AdminNotices.AnyAsync(n => n.Code == CleanupDataErrors.TrashLeft, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Folder_remove_deletes_only_the_trash_rows_of_that_folder(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var second = new LibraryFolder { LibraryId = f.LibraryId, Path = host.Folder("second") };
        await SaveAsync(host, second);
        await SaveAsync(host, Trash(f.FolderId), Trash(second.Id), Trash(second.Id));

        await using (var db = await host.ContextAsync())
        {
            var batch = new PurgeBatch(PurgeReason.FolderRemove, f.LibraryId, [], second.Id, IsFinal: true);
            foreach (var participant in host.Host.Services.GetServices<IItemPurgeParticipant>())
                await participant.ApplyAsync(db, batch, Ct);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        Assert.Equal(f.FolderId, (await check.TrashEntries.SingleAsync(Ct)).LibraryFolderId);
        var notice = await check.AdminNotices.SingleAsync(n => n.Code == CleanupDataErrors.TrashLeft, Ct);
        Assert.Contains("2 files", notice.Message, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_moves_marks_and_candidates_and_keeps_one_admin_protection(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var target = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        var source = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "b.mkv"));
        var anna = await host.AddUserAsync();
        var ben = await host.AddUserAsync();
        var early = Candidate(f, target.Id, deleteAt: T0.AddDays(3));
        var late = Candidate(f, source.Id, deleteAt: T0.AddDays(9));
        var targetLock = Keep(target.Id, host.AdminId, locked: true);
        var targetAnna = Keep(target.Id, anna);
        await SaveAsync(host, early, late, targetLock, targetAnna,
            Keep(source.Id, anna), Keep(source.Id, ben), Keep(source.Id, ben, locked: true));

        var participants = host.Host.Services.GetServices<IItemMergeParticipant>().ToList();
        var merge = new ItemMerge(f.LibraryId, [new ItemMergePair(source.Id, target.Id)], []);
        await using (var db = await host.ContextAsync())
        {
            var cleanup = participants.Single(p => p.Module == "cleanup");
            Assert.Equal([JobLockKeys.CleanupRun], await cleanup.LockKeysAsync(db, merge, Ct));
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
            {
                Assert.Null(await participant.CheckAsync(db, merge, Ct));
                await participant.ApplyAsync(db, merge, Ct);
            }
            await db.SaveChangesAsync(Ct);
            await db.MediaVersions.Where(v => v.ItemId == source.Id).ExecuteUpdateAsync(u => u.SetProperty(v => v.ItemId, target.Id), Ct);
            await db.Items.Where(i => i.Id == source.Id).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        var marks = await check.KeepMarks.ToListAsync(Ct);
        Assert.All(marks, m => Assert.Equal(target.Id, m.ItemId));
        Assert.Equal(targetLock.Id, marks.Single(m => m.Locked).Id);
        Assert.Equal(targetAnna.Id, marks.Single(m => m.UserId == anna).Id);
        Assert.Single(marks, m => m.UserId == ben && !m.Locked);
        var candidates = await check.CleanupCandidates.ToListAsync(Ct);
        Assert.All(candidates, c => Assert.Equal(target.Id, c.ItemId));
        Assert.Equal(CleanupCandidateState.Pending, candidates.Single(c => c.Id == late.Id).State);
        var loser = candidates.Single(c => c.Id == early.Id);
        Assert.Equal(CleanupCandidateState.Released, loser.State);
        Assert.Equal(CleanupReleaseReasons.Superseded, loser.ReleasedReason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_removes_marks_with_audit_and_keeps_admin_protection(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var movie = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "a.mkv"));
        var other = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Other", file: Path.Combine(f.Folder, "b.mkv"));
        var admin = await host.AddUserAsync(UserRole.Admin);
        var rule = Rule("Fixed", userSet: CleanupUserSet.Explicit);
        var pending = Candidate(f, other.Id);
        var oldAudit = new CleanupAuditEntry { Action = CleanupAuditAction.Kept, ActorId = admin, At = T0 };
        await SaveAsync(host, rule, Keep(movie.Id, admin), Keep(other.Id, admin, locked: true), oldAudit, pending,
            new CleanupRuleUser { RuleId = rule.Id, UserId = admin, Mode = CleanupRuleUserMode.Include },
            new CleanupCandidateRule { CandidateId = pending.Id, RuleId = rule.Id });

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{admin}?purgeHistory=false")).StatusCode);

        await using var check = await host.ContextAsync();
        var mark = await check.KeepMarks.SingleAsync(Ct);
        Assert.True(mark.Locked);
        Assert.Equal(SystemUsers.DeletedId, mark.UserId);
        var entries = await check.CleanupAuditEntries.ToListAsync(Ct);
        var removed = entries.Single(e => e.Action == CleanupAuditAction.KeepRemoved);
        var transferred = entries.Single(e => e.Action == CleanupAuditAction.KeepTransferred);
        Assert.Equal(host.AdminId, removed.ActorId);
        Assert.Equal(host.AdminId, transferred.ActorId);
        var subject = (string?)JsonNode.Parse(transferred.Detail)?["subject"];
        Assert.False(string.IsNullOrEmpty(subject));
        Assert.Equal(subject, (string?)JsonNode.Parse(removed.Detail)?["subject"]);
        var old = entries.Single(e => e.Id == oldAudit.Id);
        Assert.Null(old.ActorId);
        Assert.Equal(subject, (string?)JsonNode.Parse(old.Detail)?["actor"]);
        Assert.False(await check.CleanupRuleUsers.AnyAsync(Ct));
        var reset = await check.CleanupRules.SingleAsync(Ct);
        Assert.True(reset.DryRun);
        Assert.Equal(CleanupDryRunReasons.UserSetChanged, reset.DryRunReason);
        var released = await check.CleanupCandidates.SingleAsync(Ct);
        Assert.Equal(CleanupCandidateState.Released, released.State);
        Assert.Equal(CleanupReleaseReasons.Rule, released.ReleasedReason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Retention_removes_old_rows_and_tombstones_after_their_candidates(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var now = T0.AddDays(400);
        var done = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Done", file: Path.Combine(f.Folder, "a.mkv"));
        var active = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Active", file: Path.Combine(f.Folder, "b.mkv"));
        var doneVersion = await VersionAsync(host, done.Id);
        var activeVersion = await VersionAsync(host, active.Id);
        var finished = Candidate(f, done.Id, CleanupCandidateState.Deleted, versionId: doneVersion);
        var live = Candidate(f, active.Id, versionId: activeVersion);
        var run = new CleanupRun { State = CleanupRunState.Succeeded, StartedAt = T0, FinishedAt = T0 };
        var paused = new CleanupRun { State = CleanupRunState.Paused, StartedAt = T0 };
        var recentTrash = Trash(f.FolderId);
        recentTrash.PurgedAt = now.AddDays(-1);
        var oldTrash = Trash(f.FolderId);
        oldTrash.PurgedAt = T0;
        var openTrash = Trash(f.FolderId);
        var expired = Keep(done.Id, host.AdminId);
        expired.ExpiresAt = now.AddDays(-31);
        var stillValid = Keep(active.Id, host.AdminId);
        stillValid.ExpiresAt = now.AddDays(-29);
        await SaveAsync(host, finished, live, run, paused, recentTrash, oldTrash, openTrash, expired, stillValid,
            new CleanupRunItem { RunId = run.Id, ItemId = done.Id, Title = "Done" },
            new CleanupAuditEntry { RunId = run.Id, CandidateId = finished.Id, Action = CleanupAuditAction.Deleted, At = T0 },
            new CleanupAuditEntry { Action = CleanupAuditAction.Kept, At = now.AddDays(-1) });
        await using (var db = await host.ContextAsync())
            await db.MediaVersions.ExecuteUpdateAsync(u => u.SetProperty(v => v.RemovedAt, T0), Ct);

        var names = new[] { "cleanup-candidates", "cleanup-runs", "cleanup-audit", "trash-entries", "keep-marks-expired", "media-version-tombstones" };
        var steps = host.Host.Services.GetServices<IHousekeepingStep>().Where(s => names.Contains(s.Name)).OrderBy(s => s.Order).ToList();
        Assert.Equal(names, steps.Select(s => s.Name));
        foreach (var step in steps)
        {
            HousekeepingStepResult result;
            do
            {
                await using var db = await host.ContextAsync();
                await using var transaction = await db.Database.BeginTransactionAsync(Ct);
                result = await step.RunAsync(db, new HousekeepingContext(now), Ct);
                await db.SaveChangesAsync(Ct);
                await transaction.CommitAsync(Ct);
            }
            while (result.More);
        }

        await using var check = await host.ContextAsync();
        Assert.Equal(live.Id, (await check.CleanupCandidates.SingleAsync(Ct)).Id);
        Assert.Equal(paused.Id, (await check.CleanupRuns.SingleAsync(Ct)).Id);
        Assert.False(await check.CleanupRunItems.AnyAsync(Ct));
        Assert.Equal(CleanupAuditAction.Kept, (await check.CleanupAuditEntries.SingleAsync(Ct)).Action);
        Assert.Equal(new[] { recentTrash.Id, openTrash.Id }.Order(), (await check.TrashEntries.Select(t => t.Id).ToListAsync(Ct)).Order());
        Assert.Equal(stillValid.Id, (await check.KeepMarks.SingleAsync(Ct)).Id);
        Assert.False(await check.MediaVersions.AnyAsync(v => v.Id == doneVersion, Ct));
        Assert.True(await check.MediaVersions.AnyAsync(v => v.Id == activeVersion, Ct));
    }
}
