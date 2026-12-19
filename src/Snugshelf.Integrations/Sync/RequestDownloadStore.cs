using Microsoft.Extensions.Options;
using Snugshelf.Core.Requests;

namespace Snugshelf.Integrations.Sync;

/// <summary>
/// <see cref="IRequestDownloads"/>: the last queue snapshot per instance, in memory only (D146). A snapshot older than
/// <see cref="RequestSyncOptions.StaleSnapshot"/> no longer counts, so an instance that stops answering loses its downloads
/// after that time.
/// </summary>
public sealed class RequestDownloadStore(TimeProvider time, IOptions<RequestSyncOptions> options) : IRequestDownloads
{
    private readonly Lock _gate = new();
    private Dictionary<Guid, Snapshot> _snapshots = [];

    public IReadOnlyCollection<RequestDownload> Current
    {
        get
        {
            var now = time.GetUtcNow();
            var stale = options.Value.StaleSnapshot;
            lock (_gate)
                return [.. _snapshots.Values.Where(s => now - s.At <= stale).SelectMany(s => s.Downloads)];
        }
    }

    public void Set(Guid instanceId, IReadOnlyList<RequestDownload> downloads)
    {
        var now = time.GetUtcNow();
        lock (_gate)
            _snapshots[instanceId] = new Snapshot(now, downloads);
    }

    /// <summary>Drops the snapshots of instances without sent requests or held entries, and the stale ones.</summary>
    public void Retain(IReadOnlySet<Guid> instances)
    {
        var now = time.GetUtcNow();
        var stale = options.Value.StaleSnapshot;
        lock (_gate)
            _snapshots = _snapshots.Where(s => instances.Contains(s.Key) && now - s.Value.At <= stale).ToDictionary();
    }

    private sealed record Snapshot(DateTimeOffset At, IReadOnlyList<RequestDownload> Downloads);
}
