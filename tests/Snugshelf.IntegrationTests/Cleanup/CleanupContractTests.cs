using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Cleanup;

/// <summary>
/// Verträge der Lösch-Regeln aus Welle 0b, auf beiden Providern: Ausnahmen über Ebenen (D106 (4)), Kandidaten-Übergänge
/// samt Audit und Hinweis, Regel löschen und feste Auswahl (R-H2, M-5a), gelöschte Dateien und Unmonitor-Pflicht,
/// Locks und *arr-Wechsel in <c>PUT /libraries/{id}</c> (D106 (8), M-5c).
/// </summary>
public sealed class CleanupContractTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed record Show(Guid Id, Guid Season, Guid Episode, Guid Other);

    private sealed record Fixture(ItemHost Host, Guid LibraryId, string Folder)
    {
        public T Get<T>() where T : notnull => Host.Host.Services.GetRequiredService<T>();
    }

    private static async Task<Fixture> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        // Candidate stamps come from the context clock (D157): pin it to T0, the time the tests pass as "now".
        var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<TimeProvider>(new FakeTimeProvider(T0)));
        var folder = host.Folder("tv");
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, folder);
        return new Fixture(host, library.Id, folder);
    }

    private static async Task<Show> AddShowAsync(Fixture f)
    {
        var show = await f.Host.AddItemAsync(f.LibraryId, VideoKinds.Show, "Show");
        var season = await f.Host.AddItemAsync(f.LibraryId, VideoKinds.Season, "Season 1", show.Id, index: 1);
        var episode = await f.Host.AddItemAsync(f.LibraryId, VideoKinds.Episode, "Pilot", season.Id, Path.Combine(f.Folder, "e1.mkv"), 1);
        var other = await f.Host.AddItemAsync(f.LibraryId, VideoKinds.Episode, "Second", season.Id, Path.Combine(f.Folder, "e2.mkv"), 2);
        return new Show(show.Id, season.Id, episode.Id, other.Id);
    }

    private static CleanupRule Rule(string name, int grace, CleanupAction action, bool armed = true) => new()
    {
        Name = name, NameKey = User.NormalizeName(name), DryRun = !armed, GraceDays = grace, Action = action, Scope = CleanupScope.Episode,
        CreatedAt = T0, ChangedAt = T0,
    };

    private static CleanupMatch Match(Fixture f, Guid itemId) => new(itemId, null, f.LibraryId, "x", 100, [], []);

    private static async Task SaveAsync(ItemHost host, params object[] rows)
    {
        await using var db = await host.ContextAsync();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<CandidateChange> InTransactionAsync(ItemHost host, Func<SnugshelfDbContext, Task<CandidateChange>> action)
    {
        await using var db = await host.ContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var change = await action(db);
        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        change.Committed();
        return change;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Keep_marks_reach_ancestors_and_descendants_but_not_when_expired_or_from_disabled_users(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var s = await AddShowAsync(f);
        var disabled = await host.AddUserAsync();
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == disabled).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct);
        await SaveAsync(host,
            new KeepMark { ItemId = s.Episode, UserId = host.AdminId, CreatedAt = T0 },
            new KeepMark { ItemId = s.Other, UserId = disabled, CreatedAt = T0 },
            new KeepMark { ItemId = s.Other, UserId = host.AdminId, CreatedAt = T0, ExpiresAt = T0.AddDays(-1) });

        await using var check = await host.ContextAsync();
        var found = await f.Get<IKeepExceptions>().FindAsync(check, [s.Id, s.Season, s.Episode, s.Other], T0, Ct);
        Assert.Equal(KeepSource.Descendant, found[s.Id].Source);
        Assert.Equal(KeepSource.Descendant, found[s.Season].Source);
        Assert.Equal(KeepSource.Own, found[s.Episode].Source);
        Assert.False(found.ContainsKey(s.Other));

        await SaveAsync(host, new KeepMark { ItemId = s.Id, UserId = disabled, Locked = true, CreatedAt = T0 });
        var locked = await f.Get<IKeepExceptions>().FindAsync(check, [s.Other], T0, Ct);
        Assert.Equal(KeepSource.Ancestor, locked[s.Other].Source);
        Assert.True(locked[s.Other].Locked);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_rules_make_one_candidate_with_the_longest_grace_and_the_gentlest_action(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var s = await AddShowAsync(f);
        var hard = Rule("Hard", 3, CleanupAction.DeleteFiles);
        var soft = Rule("Soft", 10, CleanupAction.MoveToTrash);
        await SaveAsync(host, hard, soft);
        var candidates = f.Get<ICleanupCandidates>();
        var events = new List<Snugshelf.Core.Events.CleanupCandidateChanged>();
        using var subscription = f.Get<Snugshelf.Core.Events.IEventBus>().Subscribe<Snugshelf.Core.Events.CleanupCandidateChanged>(events.Add);

        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, hard, [Match(f, s.Episode)], T0, Ct));
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, soft, [Match(f, s.Episode)], T0.AddDays(1), Ct));
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, hard, [Match(f, s.Episode)], T0.AddDays(2), Ct));

        await using var check = await host.ContextAsync();
        var candidate = await check.CleanupCandidates.SingleAsync(Ct);
        Assert.Equal(T0.AddDays(10), candidate.DeleteAt);
        Assert.Equal(CleanupAction.MoveToTrash, candidate.Action);
        Assert.Equal(2, await check.CleanupCandidateRules.CountAsync(Ct));
        Assert.Equal(3, events.Count);
        Assert.All(events, e => Assert.Equal(candidate.Id, e.CandidateId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_upper_candidate_supersedes_lower_ones_and_blocks_new_ones(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var s = await AddShowAsync(f);
        var rule = Rule("Old", 7, CleanupAction.DeleteFiles);
        await SaveAsync(host, rule);
        var candidates = f.Get<ICleanupCandidates>();

        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, rule, [Match(f, s.Episode)], T0, Ct));
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, rule, [Match(f, s.Id)], T0, Ct));
        var blocked = await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, rule, [Match(f, s.Other)], T0, Ct));
        Assert.Equal(1, blocked.Skipped);

        await using var check = await host.ContextAsync();
        var all = await check.CleanupCandidates.ToListAsync(Ct);
        Assert.Equal(2, all.Count);
        Assert.Equal(CleanupCandidateState.Pending, all.Single(c => c.ItemId == s.Id).State);
        var lower = all.Single(c => c.ItemId == s.Episode);
        Assert.Equal(CleanupCandidateState.Released, lower.State);
        Assert.Equal(CleanupReleaseReasons.Superseded, lower.ReleasedReason);
        Assert.True(await check.CleanupAuditEntries.AnyAsync(a => a.CandidateId == lower.Id && a.Action == CleanupAuditAction.Released, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Execution_transitions_write_audit_notice_and_reset_after_restore(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var s = await AddShowAsync(f);
        var rule = Rule("Old", 7, CleanupAction.DeleteFiles);
        var run = new CleanupRun { RuleId = rule.Id, StartedAt = T0 };
        await SaveAsync(host, rule, run);
        var candidates = f.Get<ICleanupCandidates>();
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, rule, [Match(f, s.Episode), Match(f, s.Other)], T0, Ct));
        await using (var db = await host.ContextAsync())
        {
            var ids = await db.CleanupCandidates.OrderBy(c => c.ItemId == s.Episode ? 0 : 1).Select(c => c.Id).ToListAsync(Ct);
            Assert.Equal(1, (await InTransactionAsync(host, d => candidates.BeginExecutingAsync(d, ids[0], run.Id, T0, Ct))).Count);
            Assert.Equal(0, (await InTransactionAsync(host, d => candidates.BeginExecutingAsync(d, ids[0], run.Id, T0, Ct))).Count);
            await InTransactionAsync(host, async d =>
            {
                await candidates.AdvanceAsync(d, ids[0], CleanupStep.FilesDeleted, T0, Ct);
                return await candidates.CompleteAsync(d, ids[0], 1234, T0, Ct);
            });
            await InTransactionAsync(host, d => candidates.BeginExecutingAsync(d, ids[1], run.Id, T0, Ct));
            await InTransactionAsync(host, d => candidates.FailAsync(d, ids[1], CleanupErrors.PathOutside, "outside", T0, Ct));
        }

        await using (var check = await host.ContextAsync())
        {
            var done = await check.CleanupCandidates.SingleAsync(c => c.ItemId == s.Episode, Ct);
            Assert.Equal(CleanupCandidateState.Deleted, done.State);
            Assert.Equal(CleanupStep.Done, done.Step);
            var deleted = await check.CleanupAuditEntries.SingleAsync(a => a.Action == CleanupAuditAction.Deleted, Ct);
            Assert.Equal(1234, deleted.Bytes);
            Assert.Equal(run.Id, deleted.RunId);
            Assert.Null(deleted.ActorId);
            Assert.Equal(CleanupErrors.PathOutside, (await check.CleanupCandidates.SingleAsync(c => c.ItemId == s.Other, Ct)).LastError);
            Assert.True(await check.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.CandidateFailed, Ct));
        }

        var third = await host.AddItemAsync(f.LibraryId, VideoKinds.Movie, "Film", file: Path.Combine(f.Folder, "m.mkv"));
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, rule, [Match(f, third.Id)], T0, Ct));
        Guid thirdId;
        await using (var db = await host.ContextAsync())
            thirdId = await db.CleanupCandidates.Where(c => c.ItemId == third.Id).Select(c => c.Id).SingleAsync(Ct);
        await InTransactionAsync(host, db => candidates.BeginExecutingAsync(db, thirdId, run.Id, T0, Ct));
        await InTransactionAsync(host, async db =>
        {
            await candidates.AdvanceAsync(db, thirdId, CleanupStep.Unmonitored, T0, Ct);
            await candidates.AdvanceAsync(db, thirdId, CleanupStep.Verified, T0, Ct);
            return await candidates.ResetExecutingAsync(db, T0, Ct);
        });
        await using var reset = await host.ContextAsync();
        var back = await reset.CleanupCandidates.SingleAsync(c => c.Id == thirdId, Ct);
        Assert.Equal(CleanupCandidateState.Pending, back.State);
        Assert.Equal(CleanupStep.None, back.Step);
        Assert.Null(back.RunId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Keep_ends_pending_candidates_of_the_item_and_its_ancestors(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var s = await AddShowAsync(f);
        var rule = Rule("Old", 7, CleanupAction.DeleteFiles);
        await SaveAsync(host, rule);
        var candidates = f.Get<ICleanupCandidates>();
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, rule, [Match(f, s.Id)], T0, Ct));
        var kept = await InTransactionAsync(host, db => candidates.KeepAsync(db, [s.Episode], host.AdminId, T0, Ct));
        Assert.Equal(1, kept.Count);
        await using var check = await host.ContextAsync();
        Assert.Equal(CleanupCandidateState.Kept, (await check.CleanupCandidates.SingleAsync(Ct)).State);
        Assert.Equal(host.AdminId, (await check.CleanupAuditEntries.SingleAsync(a => a.Action == CleanupAuditAction.Kept, Ct)).ActorId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_rule_discards_its_paused_run_and_keeps_candidates_of_other_rules(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var s = await AddShowAsync(f);
        var gone = Rule("Gone", 7, CleanupAction.DeleteFiles);
        var stays = Rule("Stays", 7, CleanupAction.MoveToTrash);
        var job = new Job { Kind = Snugshelf.Core.Jobs.JobKinds.CleanupRun, State = JobState.WaitingForApproval, CreatedAt = T0 };
        var paused = new CleanupRun { RuleId = gone.Id, JobId = job.Id, State = CleanupRunState.Paused, PausedReason = CleanupPausedReason.Limits, StartedAt = T0 };
        await SaveAsync(host, gone, stays, job, paused);
        var candidates = f.Get<ICleanupCandidates>();
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, gone, [Match(f, s.Episode), Match(f, s.Other)], T0, Ct));
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, stays, [Match(f, s.Other)], T0, Ct));

        await using (var db = await host.ContextAsync())
        {
            await CleanupRuleTransitions.DeleteRuleAsync(db, gone.Id, T0, Ct);
            await db.SaveChangesAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        Assert.False(await check.CleanupRules.AnyAsync(r => r.Id == gone.Id, Ct));
        var run = await check.CleanupRuns.SingleAsync(Ct);
        Assert.Equal(CleanupRunState.Discarded, run.State);
        Assert.Null(run.RuleId);
        var discardedJob = await check.Jobs.SingleAsync(j => j.Id == job.Id, Ct);
        Assert.Equal(JobState.Interrupted, discardedJob.State);
        Assert.Equal(CleanupErrors.RunDiscarded, discardedJob.Error);
        Assert.Equal(CleanupCandidateState.Released, (await check.CleanupCandidates.SingleAsync(c => c.ItemId == s.Episode, Ct)).State);
        var other = await check.CleanupCandidates.SingleAsync(c => c.ItemId == s.Other, Ct);
        Assert.Equal(CleanupCandidateState.Pending, other.State);
        Assert.Equal(CleanupAction.MoveToTrash, other.Action);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_user_in_a_fixed_set_puts_the_rule_into_dry_run(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var user = await host.AddUserAsync();
        var rule = Rule("Fixed", 7, CleanupAction.DeleteFiles);
        rule.UserSet = CleanupUserSet.Explicit;
        await SaveAsync(host, rule, new CleanupRuleUser { RuleId = rule.Id, UserId = user, Mode = CleanupRuleUserMode.Include });
        await using (var db = await host.ContextAsync())
        {
            var tracked = await db.CleanupRules.SingleAsync(Ct);
            Assert.False(await CleanupRuleTransitions.CheckUserSetAsync(db, tracked, T0, Ct));
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct);
            Assert.True(await CleanupRuleTransitions.CheckUserSetAsync(db, tracked, T0, Ct));
            await db.SaveChangesAsync(Ct);
        }
        await using var check = await host.ContextAsync();
        Assert.Equal(CleanupDryRunReasons.UserSetChanged, (await check.CleanupRules.SingleAsync(Ct)).DryRunReason);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleted_files_are_recorded_once_with_one_unmonitor_duty(DatabaseKind kind)
    {
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var s = await AddShowAsync(f);
        var rule = Rule("Arr", 7, CleanupAction.DeleteViaArr);
        await SaveAsync(host, rule);
        var arr = new ArrInstance { Kind = ArrKind.Sonarr, Name = "sonarr", BaseUrl = "http://sonarr:8989", ApiKeyEncrypted = "x", CreatedAt = T0 };
        var arr4K = new ArrInstance { Kind = ArrKind.Sonarr, Name = "sonarr4k", BaseUrl = "http://sonarr4k:8989", ApiKeyEncrypted = "x", CreatedAt = T0 };
        await SaveAsync(host, arr, arr4K);
        var candidates = f.Get<ICleanupCandidates>();
        await InTransactionAsync(host, db => candidates.CreateOrMergeAsync(db, rule, [Match(f, s.Episode)], T0, Ct));
        var removals = f.Get<ICleanupFileRemovals>();
        Guid candidateId;
        await using (var db = await host.ContextAsync())
            candidateId = await db.CleanupCandidates.Select(c => c.Id).SingleAsync(Ct);
        var file = new CleanupDeletedFile(Guid.CreateVersion7(), Path.Combine(f.Folder, "e1.mkv"), 1, 11);
        for (var i = 0; i < 2; i++)
        {
            await using var db = await host.ContextAsync();
            // One duty per candidate and instance (D145): recording again adds none.
            await removals.RecordAsync(db, candidateId, [file],
                [
                    new ArrUnmonitorPending { ArrInstanceId = arr.Id, Kind = ArrUnmonitorKind.Episode, ArrIds = "{\"episodeIds\":[5]}" },
                    new ArrUnmonitorPending { ArrInstanceId = arr4K.Id, Kind = ArrUnmonitorKind.Episode, ArrIds = "{\"episodeIds\":[7]}" },
                ], T0, Ct);
            await db.SaveChangesAsync(Ct);
        }
        await using (var db = await host.ContextAsync())
            await db.CleanupCandidates.ExecuteUpdateAsync(u => u.SetProperty(c => c.State, CleanupCandidateState.Deleted), Ct);

        await using var check = await host.ContextAsync();
        Assert.Single(CleanupFiles.Read((await check.CleanupCandidates.SingleAsync(Ct)).FilesDeleted));
        var duties = await check.ArrUnmonitorPending.AsNoTracking().ToListAsync(Ct);
        Assert.Equal([(arr.Id, "{\"episodeIds\":[5]}"), (arr4K.Id, "{\"episodeIds\":[7]}")],
            duties.Select(d => (d.ArrInstanceId, d.ArrIds)).OrderBy(d => d.ArrIds, StringComparer.Ordinal));
        Assert.All(duties, d => Assert.Equal((f.LibraryId, (Guid?)candidateId), (d.LibraryId!.Value, d.CandidateId)));
        Assert.Equal([file.MediaFileId], await removals.ListAsync(check, f.LibraryId, T0.AddDays(-1), Ct));
        Assert.Empty(await removals.ListAsync(check, f.LibraryId, T0.AddDays(1), Ct));

        var delete = await host.SendAsync(HttpMethod.Delete, $"/integrations/arr/{arr.Id}");
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal(Snugshelf.Integrations.Arr.ArrErrors.UnmonitorPending, await ItemHost.CodeAsync(delete));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_update_refuses_a_held_run_lock_for_a_removed_folder_and_leaves_rules_armed(DatabaseKind kind)
    {
        // The *arr side of this test moved to ArrInstanceChangeTests in this folder: libraries have no instance since D145.
        var f = await StartAsync(kind, postgres);
        await using var host = f.Host;
        var second = host.Folder("tv2");
        var viaArr = Rule("Via arr", 7, CleanupAction.DeleteViaArr);
        var notify = Rule("Notify", 7, CleanupAction.NotifyOnly);
        await SaveAsync(host, viaArr, notify,
            new CleanupRuleLibrary { RuleId = viaArr.Id, LibraryId = f.LibraryId }, new CleanupRuleLibrary { RuleId = notify.Id, LibraryId = f.LibraryId });
        var twoFolders = await host.SendAsync(HttpMethod.Put, $"/libraries/{f.LibraryId}", new { name = "Shows", folders = new[] { f.Folder, second } });
        Assert.Equal(HttpStatusCode.OK, twoFolders.StatusCode);

        await using (await f.Get<IJobLock>().AcquireAsync(JobLockKeys.CleanupRun, Ct))
        {
            var busy = await host.SendAsync(HttpMethod.Put, $"/libraries/{f.LibraryId}", new { name = "Shows", folders = new[] { f.Folder } });
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
            Assert.Equal("library.busy", await ItemHost.CodeAsync(busy));
            var rename = await host.SendAsync(HttpMethod.Put, $"/libraries/{f.LibraryId}", new { name = "Series", folders = new[] { f.Folder, second } });
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        }

        var removed = await host.SendAsync(HttpMethod.Put, $"/libraries/{f.LibraryId}", new { name = "Series", folders = new[] { f.Folder } });
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        await using var check = await host.ContextAsync();
        Assert.Equal([false, false], await check.CleanupRules.Where(r => r.Id == viaArr.Id || r.Id == notify.Id).Select(r => r.DryRun).ToListAsync(Ct));
    }
}
