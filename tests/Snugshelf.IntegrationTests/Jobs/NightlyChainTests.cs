using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Jobs;
using Snugshelf.Server.Jobs.Nightly;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Timers;

namespace Snugshelf.IntegrationTests.Jobs;

/// <summary>Nächtliche Kette ab <c>Jobs:NightlyCron</c> (D57, D66 Punkt 1) auf beiden Providern, Glieder als Test-Handler.</summary>
public sealed class NightlyChainTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Glieder mit Test-Handler, gesteuert vom Test. Der zuletzt registrierte Handler einer Art gewinnt, also ersetzen sie
    /// echte Handler der Module (<c>cleanup-import-orphans</c> ab M3.5, Review M3.5 H-8). <c>trash-purge</c> bleibt ohne
    /// Test-Handler: Bis M4 hat es keinen, danach läuft der echte.
    /// </summary>
    private static readonly string[] Controlled = [JobKinds.Backup, JobKinds.Housekeeping, JobKinds.CleanupImportOrphans, JobKinds.DbMaintenance];

    /// <summary>Handler für die Glieder aus <see cref="Controlled"/>.</summary>
    private sealed class Links
    {
        public ConcurrentQueue<string> Ran { get; } = new();

        public Func<CancellationToken, Task> Backup { get; set; } = _ => Task.CompletedTask;
    }

    private sealed class LinkHandler(string kind, Links links) : IJobHandler
    {
        public string Kind => kind;

        public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
        {
            links.Ran.Enqueue(kind);
            if (kind == JobKinds.Backup)
                await links.Backup(cancellationToken);
        }
    }

    private static async Task<TestHost> StartAsync(TestDatabase db, Links links, params (string Key, string? Value)[] settings)
    {
        var host = await db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            foreach (var kind in Controlled)
                s.AddSingleton<IJobHandler>(new LinkHandler(kind, links));
        }, Ct, settings);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return host;
    }

    private static NightlyChain Chain(TestHost host) => host.Services.GetServices<IScheduledTimer>().OfType<NightlyChain>().Single();

    private static async Task<List<Job>> JobsAsync(TestHost host)
    {
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
        return await db.Jobs.AsNoTracking().OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).ToListAsync(Ct);
    }

    private static async Task<AdminNotice?> NoticeAsync(TestHost host)
    {
        await using var db = await host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);
        return await db.AdminNotices.AsNoTracking().SingleOrDefaultAsync(n => n.Code == NightlyChain.SkippedCode, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Links_run_one_after_another_in_order_and_links_without_handler_leave_no_row(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var links = new Links();
        await using var host = await StartAsync(db, links);

        await Chain(host).RunAsync(Ct);

        var jobs = await JobsAsync(host);
        // Erwartet: die Glieder in Kettenfolge, für die der Host einen Handler hat. Glieder ohne Handler hinterlassen keine Zeile.
        var scheduler = host.Services.GetRequiredService<JobScheduler>();
        var expected = NightlyChain.Links.Where(scheduler.CanRun).ToArray();
        Assert.Equal([JobKinds.Backup, JobKinds.Housekeeping, JobKinds.CleanupImportOrphans, JobKinds.DbMaintenance], expected.Where(Controlled.Contains));
        Assert.Equal(expected, jobs.Select(j => j.Kind).ToArray());
        Assert.All(jobs, j => Assert.Equal(JobState.Succeeded, j.State));
        // Jedes Glied erst nach dem Ende des vorigen eingestellt (kein Queued-Vorrat).
        for (var i = 1; i < jobs.Count; i++)
            Assert.True(jobs[i].CreatedAt >= jobs[i - 1].FinishedAt, $"{jobs[i].Kind} was queued before {jobs[i - 1].Kind} ended");
        Assert.Equal(jobs.Select(j => j.Kind).Where(Controlled.Contains), links.Ran);
        Assert.Null(await NoticeAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_backup_skips_housekeeping_and_counts_the_nights_in_its_own_notice(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var links = new Links { Backup = _ => throw new JobFailedException("backup.failed") };
        await using var host = await StartAsync(db, links);
        var chain = Chain(host);

        for (var night = 1; night < NightlyChain.ErrorAfterNights; night++)
            await chain.RunAsync(Ct);
        var warning = await NoticeAsync(host);
        await chain.RunAsync(Ct);
        var error = await NoticeAsync(host);

        var jobs = await JobsAsync(host);
        Assert.DoesNotContain(jobs, j => j.Kind == JobKinds.Housekeeping);
        Assert.Equal(NightlyChain.ErrorAfterNights, jobs.Count(j => j.Kind == JobKinds.DbMaintenance && j.State == JobState.Succeeded));
        Assert.Equal((AdminNoticeSeverity.Warning, NightlyChain.ErrorAfterNights - 1), (warning!.Severity, warning.Count));
        Assert.Equal((AdminNoticeSeverity.Error, NightlyChain.ErrorAfterNights), (error!.Severity, error.Count));
        Assert.Equal(string.Empty, error.Scope);
        Assert.Contains("backup failed", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restart_during_backup_runs_no_housekeeping_that_night(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var links = new Links
        {
            Backup = async ct =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            },
        };
        var host = await StartAsync(db, links);
        using var stopping = new CancellationTokenSource();
        var night = Chain(host).RunAsync(stopping.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // Herunterfahren: Der TimerScheduler bricht den Lauf der Kette ab, der Scheduler unterbricht backup.
        await stopping.CancelAsync();
        await host.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => night);

        links.Backup = _ => Task.CompletedTask;
        await using var again = await StartAsync(db, links);
        await Task.Delay(1000, Ct);

        var jobs = await JobsAsync(again);
        Assert.Equal(JobState.Interrupted, Assert.Single(jobs).State);
        Assert.Equal(JobKinds.Backup, jobs[0].Kind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_link_that_ends_before_enqueue_returns_does_not_stall_the_chain(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        // Ohne Handler-Ersatz für db-maintenance: der echte Job ist auf einer leeren DB sehr schnell.
        var links = new Links();
        await using var host = await db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            s.AddSingleton<IJobHandler>(new LinkHandler(JobKinds.Backup, links));
            s.AddSingleton<IJobHandler>(new LinkHandler(JobKinds.Housekeeping, links));
        }, Ct);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);

        for (var i = 0; i < 5; i++)
            await Chain(host).RunAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(5, (await JobsAsync(host)).Count(j => j.Kind == JobKinds.DbMaintenance && j.State == JobState.Succeeded));
    }

    [Theory]
    [InlineData("30 2 * * *", "2026-03-28T23:00:00Z", "2026-03-29T01:00:00Z", "2026-03-30T00:30:00Z")]
    [InlineData("30 2 * * *", "2026-10-24T23:00:00Z", "2026-10-25T00:30:00Z", "2026-10-26T01:30:00Z")]
    [InlineData("0 3 * * *", "2026-10-24T23:00:00Z", "2026-10-25T02:00:00Z", "2026-10-26T02:00:00Z")]
    public void NightlyCron_in_the_missing_and_the_doubled_hour_runs_once(string cron, string after, string first, string second)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var settings = new Snugshelf.Core.Configuration.SnugshelfSettings { Jobs = { NightlyCron = cron } };
        var chain = new NightlyChain(null!, null!, null!, SettingsLoadResult.Valid(settings, zone),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NightlyChain>.Instance);

        var schedule = CronSchedule.Parse(chain.Cron, zone);
        var next = schedule.Next(DateTimeOffset.Parse(after, System.Globalization.CultureInfo.InvariantCulture))!.Value;
        var afterNext = schedule.Next(next)!.Value;

        Assert.Equal(cron, chain.Cron);
        Assert.Equal(DateTimeOffset.Parse(first, System.Globalization.CultureInfo.InvariantCulture), next);
        Assert.Equal(DateTimeOffset.Parse(second, System.Globalization.CultureInfo.InvariantCulture), afterNext);
    }
}
