using Snugshelf.Cleanup.Actions.Trash;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Paths;

namespace Snugshelf.Cleanup.Actions.Files;

/// <summary>
/// Gemeinsame Prüfung beim Scharfschalten von <c>DeleteFiles</c> und <c>MoveToTrash</c> (DELETION_RULES §Sicherheitsnetze):
/// jeder Ordner der Regel-Bibliotheken da (sonst <c>cleanup.mount_missing</c>) und beschreibbar (Schreibtest, sonst
/// <c>cleanup.rule.read_only_mount</c>).
/// </summary>
public static class CleanupArmChecks
{
    public static string? CheckFolders(CleanupArmContext context, ILibraryVolumes volumes)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(volumes);
        foreach (var folder in context.Folders)
        {
            if (!volumes.Exists(folder.Path))
                return CleanupErrors.MountMissing;
            if (volumes.IsReadOnly(folder.Path))
                return CleanupErrors.RuleReadOnlyMount;
        }
        return null;
    }

    /// <summary>Fehlercode einer gescheiterten Dateioperation (EACCES/EPERM → <c>cleanup.file_access_denied</c>, nie <c>mount_missing</c>).</summary>
    public static string Code(LibraryFileResult result) => result switch
    {
        LibraryFileResult.CrossDevice => CleanupErrors.Exdev,
        LibraryFileResult.AccessDenied => CleanupErrors.FileAccessDenied,
        LibraryFileResult.Exists => CleanupErrors.TrashTargetExists,
        _ => CleanupErrors.CandidateFailed,
    };
}

/// <summary>
/// <c>DeleteFiles</c> (DELETION_RULES §Aktionen, Plan <c>m4-actions</c>): Dateien und leere Ordner löschen, ohne Missing-Frist.
/// Schritte: bis <c>FilesDeleting</c> je übrige Datei löschen (schon fehlend = gelöscht), leere Ordner bis unter den
/// Bibliotheksordner entfernen (nie den Ordner selbst, nie <c>.snugshelf-trash</c>) → <c>FilesDeleted</c> → <c>Done</c>.
/// Schreibt nie <c>MediaFile</c>/<c>MediaVersion</c>/<c>Item</c> (D106 (6)), die Schleife meldet die Dateien dem Scan.
/// </summary>
public sealed class DeleteFilesAction(CleanupFileSet fileSet, ILibraryFileSystem files, ILibraryVolumes volumes) : ICleanupAction
{
    public CleanupAction Action => CleanupAction.DeleteFiles;

    public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken) =>
        Task.FromResult(CleanupArmChecks.CheckFolders(context, volumes));

    public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken) => fileSet.PlanAsync(execution, cancellationToken);

    public async Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(plan);
        if (!CleanupSteps.IsBefore(execution.Step, CleanupStep.FilesDeleted))
            return CleanupStepResult.Done;

        var set = await fileSet.LoadAsync(execution, cancellationToken).ConfigureAwait(false);
        if (set.FailedCode is { } failed)
            return CleanupStepResult.Fail(failed, set.Message ?? failed);
        var planned = plan.Files.Select(f => f.MediaFileId).ToHashSet();
        var deleted = new List<CleanupDeletedFile>();
        // Ab der ersten Löschung kein Abbruch mehr über den Token (Re-Review R-B1): Teil-Ergebnis zurückgeben.
        foreach (var file in set.Files.Where(f => planned.Contains(f.MediaFileId)))
        {
            var outcome = files.DeleteFile(file.Path);
            if (outcome.Ok || outcome.Result == LibraryFileResult.NotFound)
            {
                deleted.Add(file.ToDeleted());
                RemoveEmptyParents(file.Path, file.FolderPath);
                continue;
            }
            return new CleanupStepResult(CleanupStep.None, deleted, CleanupArmChecks.Code(outcome.Result), $"{file.Path}: {outcome.Message}");
        }
        return new CleanupStepResult(CleanupStep.FilesDeleted, deleted);
    }

    /// <summary>Leere Elternordner bis unter <paramref name="root"/>, Halt am ersten nicht leeren und an <c>.snugshelf-trash</c>.</summary>
    private void RemoveEmptyParents(string path, string root)
    {
        for (var dir = LocalPaths.Parent(path); dir is not null && !string.Equals(dir, root, StringComparison.Ordinal) && LocalPaths.IsUnder(dir, root); dir = LocalPaths.Parent(dir))
        {
            if (string.Equals(System.IO.Path.GetFileName(dir), TrashLayout.FolderName, StringComparison.Ordinal) || !files.DeleteEmptyDirectory(dir))
                return;
        }
    }
}
