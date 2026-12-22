using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Jobs;
using Snugshelf.Integrations.Managers;

namespace Snugshelf.Integrations.Tests;

/// <summary>Partial scans of media manager folder changes (decision 9): 30 s quiet per folder, at most 5 min, at once on shutdown.</summary>
public sealed class ManagerScanDebouncerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Movies = new("00000000-0000-7000-8000-000000000001");
    private static readonly Guid Shows = new("00000000-0000-7000-8000-000000000002");

    private sealed class RecordingScheduler : IJobScheduler
    {
        public List<JobRequest> Requests { get; } = [];

        public bool Fail { get; set; }

        public Task<JobEnqueueResult> EnqueueAsync(JobRequest request, CancellationToken cancellationToken)
        {
            if (Fail)
                throw new InvalidOperationException("database down");
            Requests.Add(request);
            return Task.FromResult(new JobEnqueueResult(Guid.CreateVersion7(), true));
        }

        public Task<bool> ReleaseWaitingAsync(Guid jobId, string? parameters, CancellationToken cancellationToken) => Task.FromResult(false);

        public bool CanRun(string kind) => true;

        public ScanJobParameters Parameters(int index) =>
            JsonSerializer.Deserialize<ScanJobParameters>(Requests[index].Parameters, JobJson.Options)!;
    }

    private static (ManagerScanDebouncer Debouncer, RecordingScheduler Scheduler, FakeTimeProvider Time) Create()
    {
        var scheduler = new RecordingScheduler();
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-22T12:00:00Z", CultureInfo.InvariantCulture));
        var debouncer = new ManagerScanDebouncer(scheduler, Options.Create(new ManagerScanOptions()), time, NullLogger<ManagerScanDebouncer>.Instance);
        return (debouncer, scheduler, time);
    }

    [Fact]
    public async Task Reports_of_one_folder_within_the_quiet_time_become_one_partial_scan_after_30_quiet_seconds()
    {
        var (debouncer, scheduler, time) = Create();
        for (var i = 0; i < 20; i++)
        {
            debouncer.Add(Shows, "/media/tv/Show/Season 01");
            time.Advance(TimeSpan.FromSeconds(5));
            await debouncer.FlushAsync(all: false, Ct);
        }
        time.Advance(TimeSpan.FromSeconds(24));
        await debouncer.FlushAsync(all: false, Ct);
        Assert.Empty(scheduler.Requests);

        time.Advance(TimeSpan.FromSeconds(1));
        await debouncer.FlushAsync(all: false, Ct);

        var request = Assert.Single(scheduler.Requests);
        Assert.Equal((JobKinds.Scan, JobTargetTypes.Library, (Guid?)Shows), (request.Kind, request.TargetType, request.TargetId));
        Assert.Equal(["/media/tv/Show/Season 01"], scheduler.Parameters(0).Folders);
        Assert.Equal(ScanTriggers.Webhook, scheduler.Parameters(0).Trigger);
        Assert.Equal(0, debouncer.PendingCount);
    }

    [Fact]
    public async Task Due_folders_share_one_job_per_library_and_inner_folders_fold_into_outer_ones()
    {
        var (debouncer, scheduler, time) = Create();
        debouncer.Add(Shows, "/media/tv/A/Season 01");
        debouncer.Add(Shows, "/media/tv/B");
        debouncer.Add(Shows, "/media/tv/A");
        debouncer.Add(Shows, "/media/tv/B/Season 02");
        debouncer.Add(Movies, "/media/movies/Film (2020)");
        Assert.Equal(3, debouncer.PendingCount);

        time.Advance(TimeSpan.FromSeconds(30));
        await debouncer.FlushAsync(all: false, Ct);

        Assert.Equal(2, scheduler.Requests.Count);
        var byLibrary = scheduler.Requests.Select((r, i) => (r.TargetId, scheduler.Parameters(i).Folders)).ToDictionary(r => r.TargetId!.Value, r => r.Folders);
        Assert.Equal(["/media/tv/A", "/media/tv/B"], byLibrary[Shows]);
        Assert.Equal(["/media/movies/Film (2020)"], byLibrary[Movies]);
    }

    [Fact]
    public async Task An_outer_folder_keeps_the_first_report_time_of_the_inner_folders_it_absorbs()
    {
        var (debouncer, scheduler, time) = Create();
        debouncer.Add(Shows, "/media/tv/A/Season 01");
        for (var elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromMinutes(5); elapsed += TimeSpan.FromSeconds(20))
        {
            time.Advance(TimeSpan.FromSeconds(20));
            debouncer.Add(Shows, "/media/tv/A");
            await debouncer.FlushAsync(all: false, Ct);
        }

        Assert.Single(scheduler.Requests);
        Assert.Equal(["/media/tv/A"], scheduler.Parameters(0).Folders);
    }

    [Fact]
    public async Task Constant_reports_still_scan_after_five_minutes()
    {
        var (debouncer, scheduler, time) = Create();
        for (var elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromMinutes(5); elapsed += TimeSpan.FromSeconds(10))
        {
            debouncer.Add(Shows, "/media/tv/Show");
            await debouncer.FlushAsync(all: false, Ct);
            time.Advance(TimeSpan.FromSeconds(10));
        }
        Assert.Empty(scheduler.Requests);

        await debouncer.FlushAsync(all: false, Ct);
        Assert.Single(scheduler.Requests);
    }

    [Fact]
    public async Task Stopping_queues_pending_folders_at_once()
    {
        var (debouncer, scheduler, _) = Create();
        await debouncer.StartAsync(Ct);
        debouncer.Add(Shows, "/media/tv/Show");

        await debouncer.StopAsync(Ct);

        Assert.Equal(["/media/tv/Show"], scheduler.Parameters(0).Folders);
        Assert.Equal(0, debouncer.PendingCount);
    }

    [Fact]
    public async Task A_failed_enqueue_keeps_the_folders_for_the_next_pass()
    {
        var (debouncer, scheduler, time) = Create();
        debouncer.Add(Shows, "/media/tv/Show");
        time.Advance(TimeSpan.FromSeconds(30));
        scheduler.Fail = true;
        await debouncer.FlushAsync(all: false, Ct);
        Assert.Equal(1, debouncer.PendingCount);

        scheduler.Fail = false;
        await debouncer.FlushAsync(all: false, Ct);
        Assert.Equal(["/media/tv/Show"], scheduler.Parameters(0).Folders);
        Assert.Equal(0, debouncer.PendingCount);
    }

    [Fact]
    public void Adding_the_manager_events_twice_registers_one_debouncer_and_one_hosted_service()
    {
        var services = new ServiceCollection().AddManagerEvents().AddManagerEvents();

        Assert.Single(services, d => d.ServiceType == typeof(ManagerScanDebouncer));
        Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
    }
}
