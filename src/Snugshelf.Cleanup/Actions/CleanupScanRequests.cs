using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Paths;

namespace Snugshelf.Cleanup.Actions;

/// <summary>
/// Teil-Scan nach dem Löschen (D106 (6), Review B-2): nach dem Commit eines Schritts einen <c>scan</c> mit den Ordnern der
/// Dateien und <c>DeletedFileIds</c> einstellen und <c>FilesDeleted</c> veröffentlichen. Nur der Scanner schreibt danach
/// <c>MissingSince</c>/<c>RemovedAt</c>. Eine Stelle für <c>m4-actions</c> und <c>m4-arr-delete</c>.
/// </summary>
public sealed class CleanupScanRequests(IJobScheduler scheduler, IEventBus events)
{
    public async Task EnqueueAsync(Guid libraryId, IReadOnlyCollection<(Guid MediaFileId, string Path)> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
            return;
        var folders = files.Select(f => ArrPaths.Parent(f.Path)).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var ids = files.Select(f => f.MediaFileId).Distinct().ToList();
        var parameters = new ScanJobParameters(folders, ScanTriggers.Cleanup, ids);
        await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, libraryId, parameters), cancellationToken).ConfigureAwait(false);
        events.Publish(new FilesDeleted(libraryId, ids));
    }
}
