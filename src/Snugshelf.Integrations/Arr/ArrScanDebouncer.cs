using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Arr;

/// <summary>Entprellung der Webhook-Teil-Scans (ARCHITECTURE §5). Keine Einstellung in §9, Tests setzen die Werte per <c>services.Configure</c>.</summary>
public sealed class ArrWebhookOptions
{
    /// <summary>Ruhezeit je Ordner: Erst wenn so lange kein Aufruf mehr kam, wird gescannt (ein Staffelpaket = ein Scan).</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Spätestens so lange nach dem ersten Aufruf wird gescannt, auch wenn weiter Aufrufe kommen.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Sammelt Teil-Scan-Ordner je Bibliothek und stellt sie entprellt als <c>scan</c> mit <see cref="ScanJobParameters.Folders"/>
/// (Auslöser <see cref="ScanTriggers.Webhook"/>) ein, ein Job je Bibliothek und Durchgang. Der Scheduler führt ihn mit einem
/// wartenden Scan zusammen (D62). Beim Herunterfahren werden alle offenen Ordner sofort eingestellt (Review GAP-10), weil
/// *arr einen erfolgreichen Webhook nicht wiederholt. Der Zustand liegt nur im Speicher.
/// </summary>
public sealed partial class ArrScanDebouncer(
    IJobScheduler scheduler,
    IOptions<ArrWebhookOptions> options,
    TimeProvider time,
    ILogger<ArrScanDebouncer> logger) : BackgroundService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Dictionary<string, Pending>> _pending = [];
    private readonly SemaphoreSlim _flush = new(1, 1);

    /// <summary>Merkt einen Ordner vor. Liegt er in einem schon vorgemerkten, zählt nur der äußere.</summary>
    public void Add(Guid libraryId, string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (!_pending.TryGetValue(libraryId, out var folders))
                _pending[libraryId] = folders = new Dictionary<string, Pending>(StringComparer.Ordinal);
            if (folders.FirstOrDefault(f => ArrPaths.IsUnder(folder, f.Key)) is { Key: { } outer } match)
            {
                folders[outer] = match.Value with { Last = now };
                return;
            }
            var first = now;
            foreach (var inner in folders.Where(f => ArrPaths.IsUnder(f.Key, folder)).ToList())
            {
                first = inner.Value.First < first ? inner.Value.First : first;
                folders.Remove(inner.Key);
            }
            folders[folder] = new Pending(first, now);
        }
    }

    /// <summary>Anzahl der vorgemerkten Ordner (Tests, Diagnose).</summary>
    public int PendingCount
    {
        get
        {
            lock (_gate)
                return _pending.Values.Sum(f => f.Count);
        }
    }

    /// <summary>Stellt fällige Ordner ein (<paramref name="all"/>: alle). Scheitert das Einstellen, bleiben sie für den nächsten Durchgang.</summary>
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
            // Herunterfahren: StopAsync stellt den Rest ein.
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Webhook: partial scan of library {LibraryId} for {Count} folders (job {JobId})")]
    private static partial void LogEnqueued(ILogger logger, Guid libraryId, int count, Guid jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Webhook: partial scan of library {LibraryId} could not be queued, retrying")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception, Guid libraryId);
}
