using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Addons.DataDeletion;
using Snugshelf.Server.Addons.Install;
using static Snugshelf.IntegrationTests.Addons.DataDeletion.DataDeletionHost;

namespace Snugshelf.IntegrationTests.Addons.DataDeletion;

/// <summary>
/// Job <c>addon-delete-data</c> (work package scope item 13): exact rows deleted in every table against rows of another
/// addon and built-in rows, the request and rule effects, refusals, and a rerun after a failure in step 1 (both providers).
/// </summary>
public sealed class AddonDeleteDataJobTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Seeded(
        AddonState Gone, AddonState Other, Guid Reader, Library Movies, Item Movie, ExternalService GoneService, ExternalService OtherService,
        ExternalService ArrService, ExternalServiceTarget GoneTarget, ExternalServiceTarget OtherTarget, ExternalServiceTarget ArrTarget,
        MediaRequest Sent, MediaRequest Unsent, MediaRequest Finished, MediaRequest OtherSent, FeedSource GoneFeed, FeedSource OtherFeed,
        FeedFollow OtherFollow, CleanupRule Rule, Job GoneQueued, Job OtherQueued, Job GoneDone);

    private static async Task<Seeded> SeedAsync(DataDeletionHost host)
    {
        var gone = await host.AddStateAsync(Gone);
        var other = await host.AddStateAsync(Other, AddonStatus.Loaded);
        var reader = User("reader");
        reader.NotificationPrefs = NotificationPrefsJson.Serialize([Gone + ":new-cast", Other + ":x", "episode-aired"]);
        var movies = Library(VideoTypeNames.Movies, "Movies");
        var movie = Movie(movies.Id, "Movie");
        var goneService = Service(Gone, "shop", T0);
        var otherService = Service(Other, "shop", T0);
        var arrService = ArrRows.Service(ArrKind.Radarr, "Radarr", "http://radarr.test", T0);
        var (goneTarget, otherTarget, arrTarget) = (Target(goneService.Id), Target(otherService.Id), Target(arrService.Id));
        var sent = Request(reader.Id, "1", MediaRequestStatus.Sent, goneService.Id, goneTarget.Id);
        var unsent = Request(reader.Id, "2", MediaRequestStatus.Pending, null, goneTarget.Id);
        var finished = Request(reader.Id, "3", MediaRequestStatus.Available, goneService.Id, goneTarget.Id);
        var otherSent = Request(reader.Id, "4", MediaRequestStatus.Sent, otherService.Id, otherTarget.Id);
        var goneFeed = new FeedSource { AddonId = Gone, ExternalId = "a", Title = "Gone feed" };
        var otherFeed = new FeedSource { AddonId = Other, ExternalId = "a", Title = "Other feed" };
        var otherFollow = new FeedFollow { UserId = reader.Id, LibraryId = movies.Id, FeedSourceId = otherFeed.Id, CreatedAt = T0 };
        var goneQueued = new Job { Kind = Gone + ":sync", State = JobState.Queued, CreatedAt = T0 };
        var otherQueued = new Job { Kind = Other + ":sync", State = JobState.Queued, CreatedAt = T0 };
        var goneDone = new Job { Kind = Gone + ":sync", State = JobState.Succeeded, CreatedAt = T0, FinishedAt = T0 };
        await using (var db = await host.ContextAsync())
        {
            db.Users.Add(reader);
            db.Libraries.Add(movies);
            db.Items.Add(movie);
            db.ExternalServices.AddRange(goneService, otherService, arrService);
            db.ExternalServiceTargets.AddRange(goneTarget, otherTarget, arrTarget);
            foreach (var service in new[] { goneService, otherService, arrService })
                db.ExternalHoldings.Add(new ExternalHolding { ServiceId = service.Id, ExternalEntryKey = "1", ContentKind = "movie", QualityKey = "7", SyncedAt = T0 });
            db.ExternalPendingActions.AddRange(Pending(goneService.Id), Pending(otherService.Id));
            db.MediaRequests.AddRange(sent, unsent, finished, otherSent);
            db.FeedSources.AddRange(goneFeed, otherFeed);
            db.FeedEntries.Add(new FeedEntry { FeedSourceId = goneFeed.Id, ExternalId = "e1", Title = "Entry", PublishedAt = T0, FetchedAt = T0 });
            db.FeedFollows.AddRange(new FeedFollow { UserId = reader.Id, LibraryId = movies.Id, FeedSourceId = goneFeed.Id, CreatedAt = T0 }, otherFollow);
            db.FeedEntryStates.AddRange(
                new FeedEntryState { UserId = reader.Id, SourceKind = Gone, ExternalId = "e1", UpdatedAt = T0 },
                new FeedEntryState { UserId = reader.Id, SourceKind = Other, ExternalId = "e1", UpdatedAt = T0 });
            foreach (var kind in new[] { Gone + ":new-cast", Other + ":x", "episode-aired" })
                db.UserNotifications.Add(new UserNotification { UserId = reader.Id, Kind = kind, DedupeKey = "d", CreatedAt = T0 });
            foreach (var source in new[] { Gone + ":t", Other + ":t", ItemTheme.LocalSourceName })
                db.ItemThemes.Add(new ItemTheme { ItemId = movie.Id, SourceName = source, Path = "/themes/" + source, UpdatedAt = T0 });
            foreach (var (code, scope) in new[] { ("addon.update_available", Gone), (Gone + ".sync_failed", ""), ("addon.update_available", Other), (Other + ".sync_failed", "") })
                db.AdminNotices.Add(new AdminNotice { Code = code, Scope = scope, Message = "m", CreatedAt = T0, LastSeenAt = T0 });
            db.Jobs.AddRange(goneQueued, otherQueued, goneDone);
            db.AddonData.AddRange(AddonData.Create(Gone, AddonDataScope.Global, "k", "1", T0), AddonData.Create(Other, AddonDataScope.Global, "k", "1", T0));
            db.ImportSources.AddRange(
                new ImportSource { Type = Gone + ":shop", Name = "Archived", SourceInstanceKey = "a", ArchivedAt = T0, CreatedAt = T0 },
                new ImportSource { Type = Other + ":shop", Name = "Other", SourceInstanceKey = "b", CreatedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }
        var rule = await host.AddArmedRuleAsync(movies.Id);
        return new Seeded(gone, other, reader.Id, movies, movie, goneService, otherService, arrService, goneTarget, otherTarget, arrTarget,
            sent, unsent, finished, otherSent, goneFeed, otherFeed, otherFollow, rule, goneQueued, otherQueued, goneDone);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_job_deletes_exactly_the_rows_of_the_removed_addon(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var s = await SeedAsync(host);
        var events = new ConcurrentQueue<IDomainEvent>();
        using var subscription = host.Host.Host.Services.GetRequiredService<IEventBus>().Subscribe<IClientEvent>(e =>
        {
            if (e is RequestChangedClientEvent or NotificationPrefsClientEvent)
                events.Enqueue(e);
        });

        var job = await host.RunAsync(new AddonDataDeletionTarget(s.Gone.Id, Gone));

        Assert.Equal(new Dictionary<string, long>
        {
            ["services"] = 1, ["pending-actions"] = 1, ["requests-failed"] = 1, ["notification-prefs"] = 1, ["feed-follows"] = 1,
            ["feed-sources"] = 1, ["feed-entry-states"] = 1, ["user-notifications"] = 1, ["item-themes"] = 1, ["admin-notices"] = 2,
            ["jobs-cancelled"] = 1, ["addon-data"] = 1, ["addon-state"] = 1,
        }, JobResults.Read(job.Result));
        await using var db = await host.ContextAsync();
        Assert.Equal(Sorted(s.OtherService.Id, s.ArrService.Id), Sorted([.. await db.ExternalServices.Select(x => x.Id).ToListAsync(Ct)]));
        Assert.Equal(Sorted(s.OtherTarget.Id, s.ArrTarget.Id), Sorted([.. await db.ExternalServiceTargets.Select(x => x.Id).ToListAsync(Ct)]));
        Assert.Equal(Sorted(s.OtherService.Id, s.ArrService.Id), Sorted([.. await db.ExternalHoldings.Select(x => x.ServiceId).ToListAsync(Ct)]));
        Assert.Equal([s.OtherService.Id], await db.ExternalPendingActions.Select(x => x.ServiceId).ToListAsync(Ct));

        var requests = await db.MediaRequests.AsNoTracking().ToDictionaryAsync(r => r.Id, Ct);
        var sent = requests[s.Sent.Id];
        Assert.Equal((MediaRequestStatus.Failed, RequestErrors.DataDeleted, s.Sent.Version + 1, (Guid?)null, (Guid?)null),
            (sent.Status, sent.FailureCode, sent.Version, sent.ServiceId, sent.TargetId));
        Assert.Equal((MediaRequestStatus.Pending, (string?)null, (Guid?)null), (requests[s.Unsent.Id].Status, requests[s.Unsent.Id].FailureCode, requests[s.Unsent.Id].TargetId));
        Assert.Equal((MediaRequestStatus.Available, (string?)null), (requests[s.Finished.Id].Status, requests[s.Finished.Id].FailureCode));
        var otherSent = requests[s.OtherSent.Id];
        Assert.Equal((MediaRequestStatus.Sent, s.OtherSent.Version, (Guid?)s.OtherService.Id, (Guid?)s.OtherTarget.Id),
            (otherSent.Status, otherSent.Version, otherSent.ServiceId, otherSent.TargetId));

        Assert.Equal([s.OtherFeed.Id], await db.FeedSources.Select(x => x.Id).ToListAsync(Ct));
        Assert.Equal(0, await db.FeedEntries.CountAsync(Ct));
        Assert.Equal([s.OtherFollow.Id], await db.FeedFollows.Select(x => x.Id).ToListAsync(Ct));
        Assert.Equal([Other], await db.FeedEntryStates.Select(x => x.SourceKind).ToListAsync(Ct));
        Assert.Equal(["episode-aired", Other + ":x"], (await db.UserNotifications.Select(x => x.Kind).ToListAsync(Ct)).Order(StringComparer.Ordinal));
        Assert.Equal([ItemTheme.LocalSourceName, Other + ":t"], (await db.ItemThemes.Select(x => x.SourceName).ToListAsync(Ct)).Order(StringComparer.Ordinal));
        Assert.Equal([("addon.update_available", Other), (Other + ".sync_failed", "")],
            (await db.AdminNotices.Where(n => n.Code != CleanupDryRunReasons.ArrChanged).Select(n => new { n.Code, n.Scope }).ToListAsync(Ct)).Select(n => (n.Code, n.Scope)).Order());
        var jobs = await db.Jobs.AsNoTracking().ToDictionaryAsync(j => j.Id, Ct);
        Assert.Equal((JobState.Interrupted, AddonInstallErrors.JobDataDeleted), (jobs[s.GoneQueued.Id].State, jobs[s.GoneQueued.Id].Error));
        Assert.Equal((JobState.Queued, (string?)null), (jobs[s.OtherQueued.Id].State, jobs[s.OtherQueued.Id].Error));
        Assert.Equal(JobState.Succeeded, jobs[s.GoneDone.Id].State);
        Assert.Equal([Other], await db.AddonData.Select(d => d.AddonId).ToListAsync(Ct));
        Assert.Equal([Other, .. AddonFixtures.FirstPartyIds], await db.AddonStates.OrderBy(a => a.AddonId).Select(a => a.AddonId).ToListAsync(Ct));
        Assert.Equal([Gone + ":shop", Other + ":shop"], (await db.ImportSources.Select(x => x.Type).ToListAsync(Ct)).Order(StringComparer.Ordinal));
        Assert.Equal([Other + ":x", "episode-aired"], NotificationPrefsJson.Stored(await db.Users.Where(u => u.Id == s.Reader).Select(u => u.NotificationPrefs).SingleAsync(Ct)));

        var rule = await db.CleanupRules.AsNoTracking().SingleAsync(r => r.Id == s.Rule.Id, Ct);
        Assert.Equal((true, CleanupDryRunReasons.ArrChanged), (rule.DryRun, rule.DryRunReason));

        var audit = Assert.Single(await host.AuditsAsync());
        var detail = JsonNode.Parse(audit.Detail)!;
        Assert.Equal((host.Host.AdminId, Gone, true, 1, 1), (audit.ActorId, (string?)detail["addonId"], (bool?)detail["complete"], (int?)detail["counts"]!["services"],
            (int?)detail["counts"]!["requests-failed"]));

        Assert.Equal(2, events.Count);
        Assert.Contains(events, e => e is RequestChangedClientEvent r && r.RequestId == s.Sent.Id && r.UserId == s.Reader && r.Status == "failed");
        Assert.Contains(events, e => e is NotificationPrefsClientEvent p && p.UserId == s.Reader && p.Off.SequenceEqual(["episode-aired"]));
        Assert.True(await FreeAsync(host.Locks, JobLockKeys.AddonInstall(Gone), JobLockKeys.CleanupRun));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_held_addon_lock_fails_the_job_as_busy_and_deletes_nothing(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var s = await SeedAsync(host);

        Job job;
        await using (var held = await host.Locks.TryAcquireAsync(JobLockKeys.AddonInstall(Gone), Ct))
        {
            Assert.NotNull(held);
            job = await host.RunAsync(new AddonDataDeletionTarget(s.Gone.Id, Gone), JobState.Failed);
        }

        Assert.Equal(AddonInstallErrors.Busy, job.Error);
        await AssertUntouchedAsync(host, s);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_held_cleanup_run_fails_the_job_as_data_in_use_and_deletes_nothing(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var s = await SeedAsync(host);

        Job job;
        await using (var held = await host.Locks.TryAcquireAsync(JobLockKeys.CleanupRun, Ct))
        {
            Assert.NotNull(held);
            job = await host.RunAsync(new AddonDataDeletionTarget(s.Gone.Id, Gone), JobState.Failed);
        }

        Assert.Equal(AddonInstallErrors.DeletionRunning, job.Error);
        Assert.Equal(0, JobResults.Read(job.Result)!["services"]);
        await AssertUntouchedAsync(host, s);
        Assert.Empty(await host.AuditsAsync());
        Assert.True(await FreeAsync(host.Locks, JobLockKeys.AddonInstall(Gone)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_executing_candidate_of_the_service_fails_the_job_as_data_in_use_and_deletes_nothing_of_it(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var s = await SeedAsync(host);
        await host.AddExecutingCandidateAsync(s.Movie, s.GoneService.Id);

        var job = await host.RunAsync(new AddonDataDeletionTarget(s.Gone.Id, Gone), JobState.Failed);

        Assert.Equal(AddonInstallErrors.DeletionRunning, job.Error);
        await AssertUntouchedAsync(host, s);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_row_that_is_no_longer_removed_fails_the_job_at_its_own_check(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var s = await SeedAsync(host);
        await host.AddAsync(Library(GoneType, "Casts"));

        var inUse = await host.RunAsync(new AddonDataDeletionTarget(s.Gone.Id, Gone), JobState.Failed);
        Directory.CreateDirectory(Path.Combine(host.AddonsRoot, Gone));
        var reinstalled = await host.RunAsync(new AddonDataDeletionTarget(s.Gone.Id, Gone), JobState.Failed);

        Assert.Equal((AddonInstallErrors.DataInUse, AddonInstallErrors.NotRemoved), (inUse.Error, reinstalled.Error));
        await AssertUntouchedAsync(host, s);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_rerun_after_a_refusal_in_step_1_completes_the_deletion(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var s = await SeedAsync(host);
        var later = await host.AddAsync(Service(Gone, "vault", T0.AddMinutes(1)));
        await host.AddAsync(Pending(later.Id));
        var candidate = await host.AddExecutingCandidateAsync(s.Movie, later.Id);
        var target = new AddonDataDeletionTarget(s.Gone.Id, Gone);

        var failed = await host.RunAsync(target, JobState.Failed);

        Assert.Equal(AddonInstallErrors.DeletionRunning, failed.Error);
        Assert.Equal((1L, 1L, 0L), (JobResults.Read(failed.Result)!["services"], JobResults.Read(failed.Result)!["pending-actions"], JobResults.Read(failed.Result)!["addon-state"]));
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal([later.Id], await db.ExternalServices.Where(x => x.AddonId == Gone).Select(x => x.Id).ToListAsync(Ct));
            Assert.Equal(Sorted(later.Id, s.OtherService.Id), Sorted([.. await db.ExternalPendingActions.Select(x => x.ServiceId).ToListAsync(Ct)]));
            Assert.Equal(1, await db.AddonStates.CountAsync(a => a.AddonId == Gone, Ct));
            Assert.Equal(1, await db.AddonData.CountAsync(d => d.AddonId == Gone, Ct));
            db.CleanupCandidates.Remove(await db.CleanupCandidates.SingleAsync(c => c.Id == candidate.Id, Ct));
            await db.SaveChangesAsync(Ct);
        }

        var rerun = await host.RunAsync(target);

        Assert.Equal((1L, 1L, 0L, 1L), (JobResults.Read(rerun.Result)!["services"], JobResults.Read(rerun.Result)!["pending-actions"],
            JobResults.Read(rerun.Result)!["requests-failed"], JobResults.Read(rerun.Result)!["addon-state"]));
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(0, await db.ExternalServices.CountAsync(x => x.AddonId == Gone, Ct));
            Assert.Equal([Other, .. AddonFixtures.FirstPartyIds], await db.AddonStates.OrderBy(a => a.AddonId).Select(a => a.AddonId).ToListAsync(Ct));
            Assert.Equal([Other], await db.AddonData.Select(d => d.AddonId).ToListAsync(Ct));
        }
        var audits = await host.AuditsAsync();
        Assert.Equal([(false, 1), (true, 1)], audits.Select(a => JsonNode.Parse(a.Detail)!).Select(d => ((bool)d["complete"]!, (int)d["counts"]!["services"]!)));
    }

    private static async Task AssertUntouchedAsync(DataDeletionHost host, Seeded s)
    {
        await using var db = await host.ContextAsync();
        Assert.Equal(Sorted(s.GoneService.Id, s.OtherService.Id, s.ArrService.Id), Sorted([.. await db.ExternalServices.Select(x => x.Id).ToListAsync(Ct)]));
        Assert.Equal(2, await db.ExternalPendingActions.CountAsync(Ct));
        Assert.Equal(MediaRequestStatus.Sent, await db.MediaRequests.Where(r => r.Id == s.Sent.Id).Select(r => r.Status).SingleAsync(Ct));
        Assert.Equal(2, await db.FeedSources.CountAsync(Ct));
        Assert.Equal([Gone, Other, .. AddonFixtures.FirstPartyIds], await db.AddonStates.OrderBy(a => a.AddonId).Select(a => a.AddonId).ToListAsync(Ct));
        Assert.Equal(2, await db.AddonData.CountAsync(Ct));
        Assert.Equal(4, await db.AdminNotices.CountAsync(n => !n.Code.StartsWith("cleanup."), Ct));
        Assert.Equal(JobState.Queued, await db.Jobs.Where(j => j.Id == s.GoneQueued.Id).Select(j => j.State).SingleAsync(Ct));
        Assert.Equal(3, NotificationPrefsJson.Stored(await db.Users.Where(u => u.Id == s.Reader).Select(u => u.NotificationPrefs).SingleAsync(Ct)).Count);
        Assert.False(await db.CleanupRules.Where(r => r.Id == s.Rule.Id).Select(r => r.DryRun).SingleAsync(Ct));
    }

    private static List<Guid> Sorted(params Guid[] ids) => [.. ids.Order()];

    private static async Task<bool> FreeAsync(IJobLock locks, params string[] keys)
    {
        foreach (var key in keys)
        {
            await using var handle = await locks.TryAcquireAsync(key, Ct);
            if (handle is null)
                return false;
        }
        return true;
    }
}
