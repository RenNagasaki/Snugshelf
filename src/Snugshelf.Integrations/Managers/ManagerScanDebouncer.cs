using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Managers;

/// <summary>Debounce timing of the partial scans media managers report (decision 9). No setting; tests set the values per <c>services.Configure</c>.</summary>
public sealed class ManagerScanOptions
{
    /// <summary>Quiet time per folder: it is scanned once no report came for this long (a season pack is one scan).</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>At the latest this long after the first report it is scanned, even when more keep coming.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Collects partial scan folders per library and queues them debounced as <c>scan</c> with
/// <see cref="ScanJobParameters.Folders"/> (trigger <see cref="ScanTriggers.Webhook"/>), one job per library and pass; the
/// scheduler merges it with a waiting scan (D62). Shutdown queues every open folder at once, because a sender does not
/// repeat a successful webhook. In memory only. The generic successor of the *arr debouncer (decision 9).
/// </summary>
public sealed partial class ManagerScanDebouncer(
    IJobScheduler scheduler,
    IOptions<ManagerScanOptions> options,
    TimeProvider time,
    ILogger<ManagerScanDebouncer> logger) : BackgroundService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Dictionary<string, Pending>> _pending = [];
    private readonly SemaphoreSlim _flush = new(1, 1);

    /// <summary>Notes a folder (a normalized local path). Inside a folder already noted only the outer one counts.</summary>
    public void Add(Guid libraryId, string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (!_pending.TryGetValue(libraryId, out var folders))
                _pending[libraryId] = folders = new Dictionary<string, Pending>(StringComparer.Ordinal);
            if (folders.FirstOrDefault(f => LocalPaths.IsUnder(folder, f.Key)) is { Key: { } outer } match)
            {
                folders[outer] = match.Value with { Last = now };
                return;
            }
            var first = now;
            foreach (var inner in folders.Where(f => LocalPaths.IsUnder(f.Key, folder)).ToList())
            {
                first = inner.Value.First < first ? inner.Value.First : first;
                folders.Remove(inner.Key);
            }
            folders[folder] = new Pending(first, now);
        }
    }

    /// <summary>The noted folders of every library.</summary>
    public int PendingCount
    {
        get
        {
            lock (_gate)
                return _pending.Values.Sum(f => f.Count);
        }
    }

    /// <summary>Queues the due folders (<paramref name="all"/>: every one). A folder whose job cannot be queued stays for the next pass.</summary>
    public async Task FlushAsync(bool all, CancellationToken cancellationToken)
    {
        await _flush.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var (libraryId, folders) in TakeDue(all))
            {
                var parameters = new ScanJobParameters([.. folders.Keys.Order(StringComparer.Ordinal)], ScanTriggers.Webhook);
                try
                {
                    var job = await scheduler.EnqueueAsync(
                        JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, libraryId, parameters), cancellationToken).ConfigureAwait(false);
                    LogEnqueued(logger, libraryId, folders.Count, job.JobId);
                }
                catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    LogEnqueueFailed(logger, e, libraryId);
                    Restore(libraryId, folders);
                }
            }
        }
        finally
        {
            _flush.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.PollInterval;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(interval, time, stoppingToken).ConfigureAwait(false);
                await FlushAsync(all: false, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown: StopAsync queues the rest.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        if (PendingCount > 0)
            await FlushAsync(all: true, cancellationToken).ConfigureAwait(false);
    }

    public override void Dispose()
    {
        _flush.Dispose();
        base.Dispose();
    }

    private List<(Guid LibraryId, Dictionary<string, Pending> Folders)> TakeDue(bool all)
    {
        var now = time.GetUtcNow();
        var settings = options.Value;
        var due = new List<(Guid, Dictionary<string, Pending>)>();
        lock (_gate)
        {
            foreach (var (libraryId, folders) in _pending)
            {
                var ready = folders
                    .Where(f => all || now - f.Value.Last >= settings.Debounce || now - f.Value.First >= settings.MaxDelay)
                    .ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
                if (ready.Count == 0)
                    continue;
                foreach (var folder in ready.Keys)
                    folders.Remove(folder);
                due.Add((libraryId, ready));
            }
            foreach (var empty in _pending.Where(p => p.Value.Count == 0).Select(p => p.Key).ToList())
                _pending.Remove(empty);
        }
        return due;
    }

    private void Restore(Guid libraryId, Dictionary<string, Pending> folders)
    {
        lock (_gate)
        {
            if (!_pending.TryGetValue(libraryId, out var current))
                _pending[libraryId] = current = new Dictionary<string, Pending>(StringComparer.Ordinal);
            foreach (var (folder, pending) in folders)
                current.TryAdd(folder, pending);
        }
    }

    private readonly record struct Pending(DateTimeOffset First, DateTimeOffset Last);

    [LoggerMessage(Level = LogLevel.Information, Message = "Media manager: partial scan of library {LibraryId} for {Count} folders (job {JobId})")]
    private static partial void LogEnqueued(ILogger logger, Guid libraryId, int count, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media manager: partial scan of library {LibraryId} could not be queued, retrying")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception, Guid libraryId);
}
