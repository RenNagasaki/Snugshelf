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
        var folders = files.Select(f => LocalPaths.Parent(f.Path)).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var ids = files.Select(f => f.MediaFileId).Distinct().ToList();
        var parameters = new ScanJobParameters(folders, ScanTriggers.Cleanup, ids);
        await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, libraryId, parameters), cancellationToken).ConfigureAwait(false);
        events.Publish(new FilesDeleted(libraryId, ids));
    }

    /// <summary>
    /// Teil-Scan nach dem Zurückholen aus dem Papierkorb (Plan <c>m4-actions</c>): nur der Ordner der Datei, ohne
    /// <c>DeletedFileIds</c> und ohne <c>FilesDeleted</c>. Die Rückkehr ohne <c>ReactivatedAt</c> erkennt der Scanner an
    /// <c>TrashEntry.RestoredAt</c> (D106 (7)).
    /// </summary>
    public async Task EnqueueRestoredAsync(Guid libraryId, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (LocalPaths.Parent(path) is not { } folder)
            return;
        var parameters = new ScanJobParameters([folder], ScanTriggers.Cleanup);
        await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, libraryId, parameters), cancellationToken).ConfigureAwait(false);
    }
}
