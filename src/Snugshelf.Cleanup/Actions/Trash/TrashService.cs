using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions.Files;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Actions.Trash;

/// <summary>Ergebnis eines Papierkorb-Aufrufs: Wert oder Problem (Status, Code, englischer Text, server text D173) für den Endpunkt.</summary>
public sealed record TrashResult<T>(T? Value, int Status, string? Code = null, string? Message = null, ProblemText? Text = null,
    IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
    where T : class
{
    public static TrashResult<T> Problem(int status, string code, string message) => new(null, status, code, message);

    public static TrashResult<T> Problem(int status, string code, string message, ProblemText text) => new(null, status, code, message, text);
}

/// <summary>
/// Papierkorb-Endpunkte (Plan <c>m4-actions</c>): <see cref="RestoreAsync"/> synchron unter <c>trash</c> per <c>TryAcquire</c>
/// (belegt → 409 <c>cleanup.trash_busy</c>, D62), nie überschreibend; <see cref="RequestPurgeAsync"/> stellt <c>trash-purge</c>
/// für einen Eintrag ein (D54).
/// </summary>
public sealed class TrashService(
    IDbContextFactory<SnugshelfDbContext> contexts, IJobLock locks, IJobScheduler scheduler, ILibraryFileSystem files, ILibraryVolumes volumes, IAdminNotices notices,
    CleanupScanRequests scans, TimeProvider time)
{
    public async Task<TrashResult<TrashEntryView>> RestoreAsync(Guid id, Guid actorId, CancellationToken cancellationToken)
    {
        await using var held = await locks.TryAcquireAsync(JobLockKeys.Trash, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return TrashResult<TrashEntryView>.Problem(StatusCodes.Status409Conflict, CleanupErrors.TrashBusy, "The trash is being emptied.");
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entry = await db.TrashEntries.SingleOrDefaultAsync(e => e.Id == id, cancellationToken).ConfigureAwait(false);
        if (entry is null)
            return NotFound();
        if (entry.RestoredAt is not null || entry.PurgedAt is not null)
            return TrashResult<TrashEntryView>.Problem(StatusCodes.Status409Conflict, CleanupErrors.TrashDone, "The entry was already restored or purged.");
        var folder = await db.LibraryFolders.AsNoTracking().SingleAsync(f => f.Id == entry.LibraryFolderId, cancellationToken).ConfigureAwait(false);
        var root = LocalPaths.NormalizeLocal(folder.Path);
        var trash = LibraryPathGuard.Resolve([folder.Path], entry.TrashPath);
        var original = LibraryPathGuard.Resolve([folder.Path], entry.OriginalPath);
        if (root is null || trash is null || original is null || !TrashLayout.IsInTrash(trash, root) || LocalPaths.IsUnder(original, TrashLayout.Root(root)))
        {
            return TrashResult<TrashEntryView>.Problem(StatusCodes.Status409Conflict, CleanupErrors.PathOutside, "A path of the entry is outside its library folder.",
                ProblemText.Of("problems.cleanup.path_outside.trash_entry", ("root", folder.Path)));
        }
        if (!volumes.Exists(root))
        {
            return TrashResult<TrashEntryView>.Problem(StatusCodes.Status409Conflict, CleanupErrors.MountMissing, $"The library folder {root} is missing.",
                ProblemText.Of("problems.cleanup.mount_missing.folder", ("root", root)));
        }
        if (files.Exists(original))
            return await TargetExistsAsync(entry, original).ConfigureAwait(false);
        if (!files.Exists(trash))
            return NotFound();

        var parent = files.CreateDirectory(LocalPaths.Parent(original)!);
        if (!parent.Ok)
            return RestoreFailed(parent.Result, parent.Message ?? original, original);
        if (LibraryPathGuard.Resolve([folder.Path], original) is null)
        {
            return TrashResult<TrashEntryView>.Problem(StatusCodes.Status409Conflict, CleanupErrors.PathOutside, $"{original} crosses a symlink.",
                ProblemText.Of("problems.cleanup.path_outside.symlink", ("path", original)));
        }
        var moved = files.RenameNoReplace(trash, original);
        if (moved.Result == LibraryFileResult.Exists)
            return await TargetExistsAsync(entry, original).ConfigureAwait(false);
        if (moved.Result == LibraryFileResult.NotFound)
            return NotFound();
        if (!moved.Ok)
            return RestoreFailed(moved.Result, moved.Message ?? original, original);

        // Ab hier ist die Datei zurück: Speichern ohne Abbruch (wie R-B1).
        var ct = CancellationToken.None;
        var now = time.GetUtcNow();
        entry.RestoredAt = now;
        CleanupAudit.Add(db, CleanupAuditAction.TrashRestored, entry.ItemId, entry.CandidateId, null, actorId, now,
            new JsonObject { ["trashEntryId"] = entry.Id.ToString("D"), ["path"] = entry.OriginalPath }, entry.Size);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        TrashCleanup.RemoveEmptyParents(files, trash, root);
        await scans.EnqueueRestoredAsync(folder.LibraryId, original, ct).ConfigureAwait(false);
        return new TrashResult<TrashEntryView>(View(entry), StatusCodes.Status200OK);
    }

    public async Task<TrashResult<JobEnqueueResult>> RequestPurgeAsync(Guid id, CancellationToken cancellationToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var entry = await db.TrashEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken).ConfigureAwait(false);
            if (entry is null)
                return TrashResult<JobEnqueueResult>.Problem(StatusCodes.Status404NotFound, CleanupErrors.TrashNotFound, "The trash entry does not exist.");
            if (entry.RestoredAt is not null || entry.PurgedAt is not null)
                return TrashResult<JobEnqueueResult>.Problem(StatusCodes.Status409Conflict, CleanupErrors.TrashDone, "The entry was already restored or purged.");
        }
        var job = await scheduler.EnqueueAsync(
            JobRequest.Create(JobKinds.TrashPurge, JobTargetTypes.TrashEntry, id, new TrashPurgeJobParameters(id)), cancellationToken).ConfigureAwait(false);
        return new TrashResult<JobEnqueueResult>(job, StatusCodes.Status202Accepted);
    }

    private async Task<TrashResult<TrashEntryView>> TargetExistsAsync(TrashEntry entry, string original)
    {
        await notices.RaiseAsync(AdminNoticeSeverity.Warning, CleanupErrors.TrashTargetExists, entry.Id.ToString("D"),
            $"{original} exists, the trash entry {entry.TrashPath} was not restored.", CancellationToken.None).ConfigureAwait(false);
        return TrashResult<TrashEntryView>.Problem(StatusCodes.Status409Conflict, CleanupErrors.TrashTargetExists, $"{original} exists, nothing was overwritten.",
            ProblemText.Of("problems.cleanup.trash_target_exists.path", ("path", original)));
    }

    /// <summary>A failed file operation of the restore: its code, the English message as before, a site key per code naming the original path.</summary>
    private static TrashResult<TrashEntryView> RestoreFailed(LibraryFileResult result, string message, string original)
    {
        var code = CleanupArmChecks.Code(result);
        var text = code switch
        {
            CleanupErrors.Exdev => ProblemText.Of("problems.cleanup.exdev.restore", ("path", original)),
            CleanupErrors.FileAccessDenied => ProblemText.Of("problems.cleanup.file_access_denied.restore", ("path", original)),
            CleanupErrors.TrashTargetExists => ProblemText.Of("problems.cleanup.trash_target_exists.path", ("path", original)),
            _ => ProblemText.Of("problems.cleanup.candidate_failed.restore", ("path", original)),
        };
        return TrashResult<TrashEntryView>.Problem(StatusCodes.Status409Conflict, code, message, text);
    }

    private static TrashResult<TrashEntryView> NotFound() =>
        TrashResult<TrashEntryView>.Problem(StatusCodes.Status404NotFound, CleanupErrors.TrashNotFound, "The trash entry or its file does not exist.");

    private static TrashEntryView View(TrashEntry e) =>
        new(e.Id, e.LibraryFolderId, e.ItemId, e.MediaFileId, e.Title, e.OriginalPath, e.TrashPath, e.Size, e.DeletedAt, e.RestoredAt, e.PurgedAt);
}

/// <summary>Leere Schlüssel- und Datumsordner im Papierkorb entfernen, nie <c>.snugshelf-trash</c> selbst.</summary>
public static class TrashCleanup
{
    public static void RemoveEmptyParents(ILibraryFileSystem files, string trashPath, string libraryFolder)
    {
        ArgumentNullException.ThrowIfNull(files);
        var root = TrashLayout.Root(libraryFolder);
        for (var dir = LocalPaths.Parent(trashPath); dir is not null && TrashLayout.IsInTrash(dir, libraryFolder); dir = LocalPaths.Parent(dir))
        {
            if (string.Equals(dir, root, StringComparison.Ordinal) || !files.DeleteEmptyDirectory(dir))
                return;
        }
    }
}
