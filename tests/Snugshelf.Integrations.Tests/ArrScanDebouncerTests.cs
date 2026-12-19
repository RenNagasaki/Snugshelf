using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Jobs;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Tests;

/// <summary>Entprellung der Webhook-Teil-Scans (ARCHITECTURE §5): je Ordner 30 s Ruhe, höchstens 5 min, beim Herunterfahren sofort.</summary>
public sealed class ArrScanDebouncerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Library = Guid.CreateVersion7();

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

    private static (ArrScanDebouncer Debouncer, RecordingScheduler Scheduler, FakeTimeProvider Time) Create()
    {
        var scheduler = new RecordingScheduler();
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-11-20T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var debouncer = new ArrScanDebouncer(scheduler, Options.Create(new ArrWebhookOptions()), time, NullLogger<ArrScanDebouncer>.Instance);
        return (debouncer, scheduler, time);
    }

    [Fact]
    public async Task Twenty_calls_for_one_folder_become_one_partial_scan()
    {
        var (debouncer, scheduler, time) = Create();
        for (var i = 0; i < 20; i++)
        {
            debouncer.Add(Library, "/media/tv/Show/Season 01");
            time.Advance(TimeSpan.FromSeconds(5));
            await debouncer.FlushAsync(all: false, Ct);
        }
        Assert.Empty(scheduler.Requests);

        time.Advance(TimeSpan.FromSeconds(30));
        await debouncer.FlushAsync(all: false, Ct);

        var request = Assert.Single(scheduler.Requests);
        Assert.Equal(JobKinds.Scan, request.Kind);
        Assert.Equal(JobTargetTypes.Library, request.TargetType);
        Assert.Equal(Library, request.TargetId);
        Assert.Equal(["/media/tv/Show/Season 01"], scheduler.Parameters(0).Folders);
        Assert.Equal(ScanTriggers.Webhook, scheduler.Parameters(0).Trigger);
        Assert.Equal(0, debouncer.PendingCount);
    }

    [Fact]
    public async Task Due_folders_of_a_library_share_one_job_and_inner_folders_fold_into_outer_ones()
    {
        var (debouncer, scheduler, time) = Create();
        debouncer.Add(Library, "/media/tv/A/Season 01");
        debouncer.Add(Library, "/media/tv/B");
        debouncer.Add(Library, "/media/tv/A");
        debouncer.Add(Library, "/media/tv/B/Season 02");
        Assert.Equal(2, debouncer.PendingCount);

        time.Advance(TimeSpan.FromSeconds(31));
        await debouncer.FlushAsync(all: false, Ct);

        Assert.Single(scheduler.Requests);
        Assert.Equal(["/media/tv/A", "/media/tv/B"], scheduler.Parameters(0).Folders);
    }

    [Fact]
    public async Task Constant_calls_still_scan_after_the_maximum_delay()
    {
        var (debouncer, scheduler, time) = Create();
        for (var elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromMinutes(5); elapsed += TimeSpan.FromSeconds(10))
        {
            debouncer.Add(Library, "/media/tv/Show");
            await debouncer.FlushAsync(all: false, Ct);
            time.Advance(TimeSpan.FromSeconds(10));
        }
        await debouncer.FlushAsync(all: false, Ct);
        Assert.Single(scheduler.Requests);
    }

    [Fact]
    public async Task Stopping_queues_pending_folders_at_once()
    {
        var (debouncer, scheduler, _) = Create();
        await debouncer.StartAsync(Ct);
        debouncer.Add(Library, "/media/tv/Show");

        await debouncer.StopAsync(Ct);

        Assert.Single(scheduler.Requests);
        Assert.Equal(0, debouncer.PendingCount);
    }

    [Fact]
    public async Task A_failed_enqueue_keeps_the_folders_for_the_next_round()
    {
        var (debouncer, scheduler, time) = Create();
        debouncer.Add(Library, "/media/tv/Show");
        time.Advance(TimeSpan.FromSeconds(31));
        scheduler.Fail = true;
        await debouncer.FlushAsync(all: false, Ct);
        Assert.Equal(1, debouncer.PendingCount);

        scheduler.Fail = false;
        await debouncer.FlushAsync(all: false, Ct);
        Assert.Single(scheduler.Requests);
    }
}
