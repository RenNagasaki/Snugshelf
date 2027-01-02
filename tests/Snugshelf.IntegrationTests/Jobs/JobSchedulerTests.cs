using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Cleanup.Actions.Trash;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Jobs;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Jobs;

/// <summary>Job-System (M1 Welle 0, D54, DATA_MODEL „Job“) auf beiden Providern.</summary>
public sealed class JobSchedulerTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    /// <summary>Handler für <c>backup</c> und <c>scan</c>, gesteuert vom Test.</summary>
    private sealed class Probe
    {
        public ConcurrentQueue<Guid> Ran { get; } = new();

        public Func<IJobContext, CancellationToken, Task> Behavior { get; set; } = (_, _) => Task.CompletedTask;
    }

    private sealed class ProbeHandler(string kind, Probe probe) : IJobHandler
    {
        public string Kind => kind;

        public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
        {
            probe.Ran.Enqueue(context.JobId);
            await probe.Behavior(context, cancellationToken);
        }
    }

    private static Action<IServiceCollection> WithProbe(Probe probe) => services =>
    {
        services.AddTestAuth();
        services.AddSingleton<IJobHandler>(new ProbeHandler(JobKinds.Backup, probe));
        services.AddSingleton<IJobHandler>(new ProbeHandler(JobKinds.Scan, probe));
    };

    private static async Task<TestHost> StartAsync(TestDatabase db, Action<IServiceCollection> services)
    {
        var host = await TestHost.StartAsync(db.Root, db.Settings(), Ct, services);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return host;
    }

    private static async Task<Job> WaitForStateAsync(TestHost host, Guid id, params JobState[] states)
    {
        var contexts = host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            await using var db = await contexts.CreateDbContextAsync(Ct);
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
            if (states.Contains(job.State))
                return job;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Job {id} stayed {job.State}, expected {string.Join("/", states)}");
            await Task.Delay(20, Ct);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Enqueued_job_runs_and_succeeds(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var probe = new Probe { Behavior = (c, _) => { c.ReportProgress(0.5); return Task.CompletedTask; } };
        await using var host = await StartAsync(db, WithProbe(probe));

        var result = await host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.Backup), Ct);

        var job = await WaitForStateAsync(host, result.JobId, JobState.Succeeded);
        Assert.True(result.Created);
        Assert.Equal(1d, job.Progress);
        Assert.NotNull(job.StartedAt);
        Assert.NotNull(job.FinishedAt);
        Assert.Null(job.Error);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_handler_that_parks_its_own_job_stays_waiting_without_finished_at(DatabaseKind kind)
    {
        // Angehaltener cleanup-run (Review H-6): Der Handler setzt seine Zeile per bedingtem Update auf WaitingForApproval.
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var probe = new Probe
        {
            Behavior = async (c, ct) =>
            {
                if (c.TargetType is not null)
                    return; // scan: endet normal
                await using var context = db.CreateContexts().CreateDbContext();
                await context.Jobs.Where(j => j.Id == c.JobId && j.State == JobState.Running)
                    .ExecuteUpdateAsync(u => u.SetProperty(j => j.State, JobState.WaitingForApproval), ct);
                c.ReportProgress(0.4);
            },
        };
        await using var host = await StartAsync(db, WithProbe(probe));
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        var parked = (await scheduler.EnqueueAsync(new JobRequest(JobKinds.Backup), Ct)).JobId;
        var done = (await scheduler.EnqueueAsync(new JobRequest(JobKinds.Scan, JobTargetTypes.Library, Guid.CreateVersion7()), Ct)).JobId;

        Assert.NotNull((await WaitForStateAsync(host, done, JobState.Succeeded)).FinishedAt);
        var deadline = DateTime.UtcNow + Wait;
        Job job;
        do
        {
            await using var context = db.CreateContexts().CreateDbContext();
            job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == parked, Ct);
            if (job.Progress == 0.4)
                break;
            await Task.Delay(20, Ct);
        }
        while (DateTime.UtcNow < deadline);
        Assert.Equal((JobState.WaitingForApproval, 0.4, (DateTimeOffset?)null), (job.State, job.Progress, job.FinishedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_job_still_waiting_when_the_server_stops_stays_queued_and_runs_after_the_restart(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var waiting = Guid.Empty;
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe();
        probe.Behavior = async (c, ct) =>
        {
            if (c.TargetType is null)
                return;
            await queued.Task;
            // The newest callback runs first: the slots get free while the scheduler still waits for one.
            await using var first = ct.Register(() =>
            {
                stopping.TrySetResult();
                SpinWait.SpinUntil(() => probe.Ran.Contains(waiting), TimeSpan.FromSeconds(1));
            });
            armed.TrySetResult();
            await stopping.Task;
        };
        await using (var host = await StartAsync(db, WithProbe(probe)))
        {
            var scheduler = host.Services.GetRequiredService<IJobScheduler>();
            for (var i = 0; i < JobScheduler.MaxParallel; i++)
            {
                var held = await scheduler.EnqueueAsync(new JobRequest(JobKinds.Scan, JobTargetTypes.Library, Guid.CreateVersion7()), Ct);
                await WaitForStateAsync(host, held.JobId, JobState.Running);
            }
            waiting = (await scheduler.EnqueueAsync(new JobRequest(JobKinds.Backup), Ct)).JobId;
            await WaitForStateAsync(host, waiting, JobState.Queued);
            queued.SetResult();
            await armed.Task.WaitAsync(Wait, Ct);
        }

        await using (var context = db.CreateContexts().CreateDbContext())
            Assert.Equal(JobState.Queued, (await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == waiting, Ct)).State);
        Assert.DoesNotContain(waiting, probe.Ran);

        await using var restarted = await StartAsync(db, WithProbe(probe));
        await WaitForStateAsync(restarted, waiting, JobState.Succeeded);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Releasing_a_waiting_job_runs_it_with_new_parameters_and_only_once(DatabaseKind kind)
    {
        // M4 approve (Re-Review R-H1): ein wartender Job läuft nach ReleaseWaitingAsync ohne Neustart.
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var seen = new ConcurrentQueue<string>();
        var probe = new Probe { Behavior = (c, _) => { seen.Enqueue(c.Parameters); return Task.CompletedTask; } };
        await using var host = await StartAsync(db, WithProbe(probe));
        var waiting = new Job { Kind = JobKinds.Backup, State = JobState.WaitingForApproval, CreatedAt = DateTimeOffset.UtcNow, Parameters = "{\"old\":1}" };
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            context.Jobs.Add(waiting);
            await context.SaveChangesAsync(Ct);
        }
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        Assert.True(await scheduler.ReleaseWaitingAsync(waiting.Id, "{\"runId\":2}", Ct));

        var done = await WaitForStateAsync(host, waiting.Id, JobState.Succeeded);
        Assert.Equal(["{\"runId\":2}"], seen);
        Assert.Equal("{\"runId\":2}", done.Parameters);
        Assert.False(await scheduler.ReleaseWaitingAsync(waiting.Id, null, Ct));
        Assert.False(await scheduler.ReleaseWaitingAsync(Guid.CreateVersion7(), null, Ct));
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => scheduler.ReleaseWaitingAsync(waiting.Id, "{not json", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Failing_handler_ends_failed_with_its_code(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var probe = new Probe { Behavior = (_, _) => throw new JobFailedException("item.not_removed") };
        // Seit M4 hat jede Art einen Handler; hier fehlt der von trash-purge absichtlich.
        await using var host = await StartAsync(db, services =>
        {
            WithProbe(probe)(services);
            foreach (var handler in services.Where(d => d.ServiceType == typeof(IJobHandler)
                         && d.ImplementationType == typeof(TrashPurgeJobHandler)).ToList())
                services.Remove(handler);
        });
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        var failed = await scheduler.EnqueueAsync(new JobRequest(JobKinds.Backup), Ct);
        var noHandler = await scheduler.EnqueueAsync(new JobRequest(JobKinds.TrashPurge), Ct);

        Assert.Equal("item.not_removed", (await WaitForStateAsync(host, failed.JobId, JobState.Failed)).Error);
        Assert.Equal(JobErrors.NoHandler, (await WaitForStateAsync(host, noHandler.JobId, JobState.Failed)).Error);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_queued_job_of_a_kind_this_version_does_not_know_ends_failed_at_the_start(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var old = new Job { Kind = "anime-mapping", State = JobState.Queued, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-10) };
        var known = new Job { Kind = JobKinds.Backup, State = JobState.Queued, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-5) };
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            context.Jobs.AddRange(old, known);
            await context.SaveChangesAsync(Ct);
        }
        var probe = new Probe();

        await using var host = await StartAsync(db, WithProbe(probe));

        Assert.Equal("jobs.no_handler", (await WaitForStateAsync(host, old.Id, JobState.Failed)).Error);
        await WaitForStateAsync(host, known.Id, JobState.Succeeded);
        Assert.Equal([known.Id], probe.Ran);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Result_counters_are_stored_with_the_final_state_also_on_failure(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var fail = false;
        var probe = new Probe
        {
            Behavior = (c, _) =>
            {
                c.SetResult(new Dictionary<string, long> { ["first"] = 1 });
                c.SetResult(new Dictionary<string, long> { ["zeta"] = 3, ["admin-notices"] = 12 });
                return fail ? throw new JobFailedException("housekeeping.step_failed") : Task.CompletedTask;
            },
        };
        await using var host = await StartAsync(db, WithProbe(probe));
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();

        var succeeded = await WaitForStateAsync(host, (await scheduler.EnqueueAsync(new JobRequest(JobKinds.Backup), Ct)).JobId, JobState.Succeeded);
        fail = true;
        var failed = await WaitForStateAsync(host, (await scheduler.EnqueueAsync(new JobRequest(JobKinds.Backup), Ct)).JobId, JobState.Failed);

        // Der letzte Aufruf gilt, Schlüssel sortiert (D65).
        Assert.Equal("{\"admin-notices\":12,\"zeta\":3}", succeeded.Result);
        Assert.Equal(succeeded.Result, failed.Result);
        Assert.Equal(new Dictionary<string, long> { ["admin-notices"] = 12, ["zeta"] = 3 }, JobView.From(failed).Result);
        Assert.Throws<ArgumentException>(() => JobResults.Write(new Dictionary<string, long> { [""] = 1 }));
        Assert.Throws<ArgumentException>(() => JobResults.Write(Enumerable.Range(0, JobResults.MaxEntries + 1).ToDictionary(i => $"k{i}", i => (long)i)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scan_requests_merge_into_the_waiting_scan_not_the_running_one(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var release = new TaskCompletionSource();
        var seen = new ConcurrentQueue<ScanJobParameters>();
        var probe = new Probe { Behavior = async (c, ct) => { seen.Enqueue(c.ReadParameters<ScanJobParameters>()); await release.Task.WaitAsync(ct); } };
        await using var host = await StartAsync(db, WithProbe(probe));
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();
        var library = Guid.CreateVersion7();
        JobRequest Partial(string folder) => JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, library, new ScanJobParameters([folder], ScanTriggers.Webhook));

        var running = await scheduler.EnqueueAsync(Partial("/m/a"), Ct);
        await WaitForStateAsync(host, running.JobId, JobState.Running);
        var waiting = await scheduler.EnqueueAsync(Partial("/m/b"), Ct);
        var merged = await scheduler.EnqueueAsync(Partial("/m/c"), Ct);
        var other = await scheduler.EnqueueAsync(Partial("/m/x") with { TargetId = Guid.CreateVersion7() }, Ct);

        Assert.True(waiting.Created);
        Assert.NotEqual(running.JobId, waiting.JobId);
        Assert.False(merged.Created);
        Assert.Equal(waiting.JobId, merged.JobId);
        Assert.True(other.Created);
        release.SetResult();
        await WaitForStateAsync(host, waiting.JobId, JobState.Succeeded);
        Assert.Contains(seen, p => p.Folders is ["/m/b", "/m/c"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Refresh_requests_beyond_the_id_limit_merge_into_a_library_refresh(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var release = new TaskCompletionSource();
        var seen = new ConcurrentQueue<MetadataRefreshJobParameters>();
        var probe = new Probe { Behavior = async (c, ct) => { seen.Enqueue(c.ReadParameters<MetadataRefreshJobParameters>()); await release.Task.WaitAsync(ct); } };
        await using var host = await StartAsync(db, services =>
        {
            WithProbe(probe)(services);
            services.AddSingleton<IJobHandler>(new ProbeHandler(JobKinds.MetadataRefresh, probe));
        });
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();
        var library = Guid.CreateVersion7();
        JobRequest Refresh(int count) => JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, library,
            new MetadataRefreshJobParameters([.. Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7())]));

        var running = await scheduler.EnqueueAsync(Refresh(1), Ct);
        await WaitForStateAsync(host, running.JobId, JobState.Running);
        var waiting = await scheduler.EnqueueAsync(Refresh(JobParameterLimits.MaxIds), Ct);
        var merged = await scheduler.EnqueueAsync(Refresh(600), Ct);

        Assert.Equal(waiting.JobId, merged.JobId);
        release.SetResult();
        await WaitForStateAsync(host, waiting.JobId, JobState.Succeeded);
        Assert.Contains(seen, p => p.ItemIds is null);
    }

    [Fact]
    public void Full_scan_wins_when_merging()
    {
        var partial = new ScanJobParameters(["/m/a"], ScanTriggers.Webhook);
        var full = new ScanJobParameters(null, ScanTriggers.Manual);

        Assert.Null(ScanJobParameters.Merge(partial, full).Folders);
        Assert.Null(ScanJobParameters.Merge(full, partial).Folders);
        Assert.Equal(["/m/a", "/m/b"], ScanJobParameters.Merge(partial, partial with { Folders = ["/m/b", "/m/a"] }).Folders);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Partial_unique_index_rejects_a_second_active_job_per_target(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using (var host = await StartAsync(db, WithProbe(new Probe())))
        {
        }
        await using var context = db.CreateContexts().CreateDbContext();
        var target = Guid.CreateVersion7();
        Job Scan(JobState state) => new() { Kind = JobKinds.Scan, State = state, TargetType = JobTargetTypes.Library, TargetId = target, CreatedAt = DateTimeOffset.UtcNow };
        Job Purge(JobState state) => new() { Kind = JobKinds.ItemPurge, State = state, TargetType = JobTargetTypes.Item, TargetId = target, CreatedAt = DateTimeOffset.UtcNow };
        context.Jobs.AddRange(Scan(JobState.Succeeded), Scan(JobState.Running), Scan(JobState.Queued), Purge(JobState.Failed), Purge(JobState.Running));
        context.Jobs.Add(new Job { Kind = JobKinds.Backup, State = JobState.Queued, CreatedAt = DateTimeOffset.UtcNow });
        context.Jobs.Add(new Job { Kind = JobKinds.Backup, State = JobState.Queued, CreatedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync(Ct);

        context.Jobs.Add(Scan(JobState.Queued));
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(Ct));
        context.ChangeTracker.Clear();
        context.Jobs.Add(Purge(JobState.Queued));
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Restart_interrupts_running_resumes_queued_in_order_and_never_waiting(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        await using (var first = await StartAsync(db, WithProbe(new Probe())))
        {
        }
        Guid running, waiting;
        var queued = new List<Guid>();
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            var start = DateTimeOffset.UtcNow.AddMinutes(-10);
            var runningJob = new Job { Kind = JobKinds.Backup, State = JobState.Running, CreatedAt = start, StartedAt = start };
            var waitingJob = new Job { Kind = JobKinds.CleanupRun, State = JobState.WaitingForApproval, CreatedAt = start };
            context.Jobs.AddRange(runningJob, waitingJob);
            for (var i = 0; i < 3; i++)
            {
                var job = new Job { Kind = JobKinds.Scan, State = JobState.Queued, TargetType = JobTargetTypes.Library, TargetId = Guid.CreateVersion7(), CreatedAt = start.AddSeconds(i) };
                context.Jobs.Add(job);
                queued.Add(job.Id);
            }
            await context.SaveChangesAsync(Ct);
            running = runningJob.Id;
            waiting = waitingJob.Id;
        }

        var probe = new Probe();
        await using var host = await StartAsync(db, WithProbe(probe));

        var interrupted = await WaitForStateAsync(host, running, JobState.Interrupted);
        Assert.Equal(JobErrors.Restarted, interrupted.Error);
        foreach (var id in queued)
            await WaitForStateAsync(host, id, JobState.Succeeded);
        // Eingelesen wird nach CreatedAt, gestartet bis zu MaxParallel zugleich: die Reihenfolge im Handler ist offen.
        Assert.Equal(queued.Order(), probe.Ran.Order());
        Assert.Equal(JobState.WaitingForApproval, (await WaitForStateAsync(host, waiting, JobState.WaitingForApproval)).State);
        Assert.DoesNotContain(running, probe.Ran);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Shutdown_interrupts_a_running_job(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var probe = new Probe { Behavior = (_, ct) => Task.Delay(Timeout.Infinite, ct) };
        Guid id;
        await using (var host = await StartAsync(db, WithProbe(probe)))
        {
            id = (await host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(JobKinds.Backup), Ct)).JobId;
            await WaitForStateAsync(host, id, JobState.Running);
        }

        await using var context = db.CreateContexts().CreateDbContext();
        var job = await context.Jobs.SingleAsync(j => j.Id == id, Ct);
        Assert.Equal(JobState.Interrupted, job.State);
        Assert.Equal(JobErrors.Shutdown, job.Error);
    }

    [Fact]
    public async Task Jobs_api_is_admin_only_and_starts_only_allowed_kinds()
    {
        using var db = await TestDatabase.CreateAsync(DatabaseKind.Sqlite, postgres, Ct);
        // Ohne die Handler der Module: So bleibt eine startbare Art ohne Handler (kind_unavailable), auch wenn spätere
        // Pläne cleanup-import-orphans umsetzen (Review M3.5 H-8).
        await using var host = await StartAsync(db, services =>
        {
            services.RemoveAll<IJobHandler>();
            WithProbe(new Probe())(services);
        });
        using var client = host.CreateClient();
        var admin = Guid.CreateVersion7();

        using (var asUser = new HttpRequestMessage(HttpMethod.Get, "/api/v1/jobs"))
        {
            asUser.Headers.Authorization = TestAuth.User(Guid.CreateVersion7());
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(asUser, Ct)).StatusCode);
        }

        async Task<HttpResponseMessage> PostAsync(string kind)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs") { Content = JsonContent.Create(new { kind }) };
            request.Headers.Authorization = TestAuth.Admin(admin);
            return await client.SendAsync(request, Ct);
        }

        var accepted = await PostAsync(JobKinds.Backup);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var jobId = (await accepted.Content.ReadFromJsonAsync<JobAccepted>(Ct))!.JobId;
        Assert.Contains("jobs.kind_not_allowed", await (await PostAsync(JobKinds.LibraryDelete)).Content.ReadAsStringAsync(Ct));
        // Im Test-Host ohne Handler (siehe oben).
        var unavailable = await PostAsync(JobKinds.CleanupImportOrphans);
        Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
        Assert.Contains("jobs.kind_unavailable", await unavailable.Content.ReadAsStringAsync(Ct));

        await WaitForStateAsync(host, jobId, JobState.Succeeded);
        using var list = new HttpRequestMessage(HttpMethod.Get, "/api/v1/jobs?kind=backup");
        list.Headers.Authorization = TestAuth.Admin(admin);
        var jobs = await (await client.SendAsync(list, Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains(jobId.ToString(), jobs);
        Assert.DoesNotContain("parameters", jobs, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_jobs_start_by_hand_for_one_or_every_library(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var probe = new Probe { Behavior = (_, ct) => Task.Delay(Timeout.Infinite, ct) };
        await using var host = await StartAsync(db, services =>
        {
            services.RemoveAll<IJobHandler>();
            WithProbe(probe)(services);
            services.AddSingleton<IJobHandler>(new ProbeHandler(JobKinds.MetadataRefresh, probe));
            services.AddSingleton<IJobHandler>(new ProbeHandler(JobKinds.Trickplay, probe));
        });
        using var client = host.CreateClient();
        var admin = Guid.CreateVersion7();

        async Task<HttpResponseMessage> PostAsync(object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs") { Content = JsonContent.Create(body) };
            request.Headers.Authorization = TestAuth.Admin(admin);
            return await client.SendAsync(request, Ct);
        }

        var none = await PostAsync(new { kind = JobKinds.Scan });
        Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);
        Assert.Contains("jobs.no_libraries", await none.Content.ReadAsStringAsync(Ct));

        var films = new Library { Name = "Films", Type = VideoTypeNames.Movies, CreatedAt = DateTimeOffset.UtcNow };
        var shows = new Library { Name = "Shows", Type = VideoTypeNames.Shows, CreatedAt = DateTimeOffset.UtcNow };
        var gone = new Library { Name = "Gone", Type = VideoTypeNames.Movies, CreatedAt = DateTimeOffset.UtcNow, DeletingAt = DateTimeOffset.UtcNow };
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            context.Libraries.AddRange(films, shows, gone);
            await context.SaveChangesAsync(Ct);
        }

        var all = await PostAsync(new { kind = JobKinds.Scan });
        Assert.Equal(HttpStatusCode.Accepted, all.StatusCode);
        var started = (await all.Content.ReadFromJsonAsync<JobsAccepted>(Ct))!;
        Assert.Equal(2, started.JobIds.Count);
        Assert.Equal(started.JobIds[0], started.JobId);
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            var targets = await context.Jobs.AsNoTracking().Where(j => started.JobIds.Contains(j.Id)).Select(j => new { j.Kind, j.TargetType, j.TargetId }).ToListAsync(Ct);
            Assert.All(targets, t => Assert.Equal((JobKinds.Scan, JobTargetTypes.Library), (t.Kind, t.TargetType)));
            Assert.Equal(new[] { films.Id, shows.Id }.Order(), targets.Select(t => t.TargetId!.Value).Order());
        }

        var one = await PostAsync(new { kind = JobKinds.MetadataRefresh, libraryId = shows.Id });
        Assert.Equal(HttpStatusCode.Accepted, one.StatusCode);
        var refresh = (await one.Content.ReadFromJsonAsync<JobsAccepted>(Ct))!;
        Assert.Equal([refresh.JobId], refresh.JobIds);

        var trickplay = (await (await PostAsync(new { kind = JobKinds.Trickplay })).Content.ReadFromJsonAsync<JobsAccepted>(Ct))!;
        await using (var context = db.CreateContexts().CreateDbContext())
        {
            var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == refresh.JobId, Ct);
            Assert.Equal((JobKinds.MetadataRefresh, shows.Id), (job.Kind, job.TargetId));
            var everyLibrary = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == trickplay.JobId, Ct);
            Assert.Equal((JobKinds.Trickplay, (Guid?)null), (everyLibrary.Kind, everyLibrary.TargetId));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(new { kind = JobKinds.Scan, libraryId = Guid.CreateVersion7() })).StatusCode);
        var deleting = await PostAsync(new { kind = JobKinds.Trickplay, libraryId = gone.Id });
        Assert.Equal(HttpStatusCode.Conflict, deleting.StatusCode);
        Assert.Contains("library.deleting", await deleting.Content.ReadAsStringAsync(Ct));
        var foreign = await PostAsync(new { kind = JobKinds.Backup, libraryId = films.Id });
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Contains("request.invalid", await foreign.Content.ReadAsStringAsync(Ct));
    }

    private sealed record JobsAccepted(Guid JobId, IReadOnlyList<Guid> JobIds);

    private sealed record JobAccepted(Guid JobId);
}
