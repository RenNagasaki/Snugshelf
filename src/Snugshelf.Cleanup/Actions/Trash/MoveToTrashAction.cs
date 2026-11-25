using Snugshelf.Cleanup.Actions.Files;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Paths;

namespace Snugshelf.Cleanup.Actions.Trash;

/// <summary>
/// <c>MoveToTrash</c> (DELETION_RULES §Aktionen, Plan <c>m4-actions</c>, Re-Review R-H4, R-H5): jede Datei in den Papierkorb
/// ihres Bibliotheksordners (<see cref="TrashLayout"/>), nur über <see cref="ILibraryFileSystem.RenameNoReplace"/>
/// (EXDEV → <c>cleanup.exdev</c>, belegtes Ziel → Fehler, nie kopieren, nie überschreiben). Je Datei eine <see cref="TrashEntry"/>
/// im Schritt-Ergebnis, die Schleife schreibt sie unter dem <c>trash</c>-Lock (<see cref="StepLockKeys"/>) über Schritt und Commit.
/// Fehlt beim Retry die Quelle, sucht sie unter <c>.snugshelf-trash/*/&lt;key&gt;/</c>: gefunden → Zeile mit diesem Pfad,
/// sonst gelöscht ohne Zeile plus Admin-Hinweis. Nicht scharf schaltbar mit <c>diskFreePercent</c> (der Papierkorb gibt
/// keinen Platz frei) und nicht auf read-only Ordnern.
/// </summary>
public sealed class MoveToTrashAction(CleanupFileSet fileSet, ILibraryFileSystem files, IAdminNotices notices, TimeProvider time) : ICleanupAction
{
    public CleanupAction Action => CleanupAction.MoveToTrash;

    public IReadOnlyList<string> StepLockKeys { get; } = [JobLockKeys.Trash];

    public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Eigene Prüfung bis zum Merge von m4-rules (CleanupConditions.UsesField), Review N-2.
        if (CleanupConditions.Fields(context.Conditions).Contains(CleanupConditionFields.DiskFreePercent, StringComparer.Ordinal))
            return Task.FromResult<string?>(CleanupErrors.RuleActionInvalid);
        return Task.FromResult(CleanupArmChecks.CheckFolders(context, files));
    }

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
        var now = time.GetUtcNow();
        var deleted = new List<CleanupDeletedFile>();
        var entries = new List<TrashEntry>();
        var lost = new List<string>();
        string? code = null, message = null;
        // Ab dem ersten rename kein Abbruch mehr über den Token (Re-Review R-B1).
        foreach (var file in set.Files.Where(f => planned.Contains(f.MediaFileId)))
        {
            var key = TrashLayout.Key(execution.CandidateId, file.MediaFileId);
            var name = Path.GetFileName(file.Path);
            if (!files.Exists(file.Path))
            {
                Recover(file, key, name, now, deleted, entries, lost);
                continue;
            }
            var target = TrashLayout.Target(file.FolderPath, now, key, name);
            var created = files.CreateDirectory(ArrPaths.Parent(target)!);
            if (!created.Ok)
            {
                (code, message) = (CleanupArmChecks.Code(created.Result), $"{TrashLayout.Root(file.FolderPath)}: {created.Message}");
                break;
            }
            // Papierkorb selbst kein Symlink (Sicherheitsnetz), geprüft nach dem Anlegen.
            if (LibraryPathGuard.Resolve([file.FolderPath], target) is null)
            {
                (code, message) = (CleanupErrors.PathOutside, $"{target} crosses a symlink.");
                break;
            }
            var moved = files.RenameNoReplace(file.Path, target);
            if (moved.Ok)
            {
                deleted.Add(file.ToDeleted());
                entries.Add(Entry(file, target, now));
            }
            else if (moved.Result == LibraryFileResult.NotFound)
            {
                Recover(file, key, name, now, deleted, entries, lost);
            }
            else
            {
                (code, message) = (CleanupArmChecks.Code(moved.Result), $"{file.Path}: {moved.Message}");
                break;
            }
        }
        if (lost.Count > 0)
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, CleanupErrors.TrashNotFound, execution.CandidateId.ToString("D"),
                $"{lost.Count} file(s) of the candidate were neither at their place nor in the trash: {string.Join(", ", lost)}", CancellationToken.None)
                .ConfigureAwait(false);
        }
        return code is null
            ? new CleanupStepResult(CleanupStep.FilesDeleted, deleted) { TrashEntries = entries }
            : new CleanupStepResult(CleanupStep.None, deleted, code, message) { TrashEntries = entries };
    }

    /// <summary>Quelle fehlt (Retry nach Absturz vor dem Commit): Ziel aus stabilen IDs suchen (Re-Review R-H4).</summary>
    private static void Recover(CleanupSetFile file, string key, string name, DateTimeOffset now, List<CleanupDeletedFile> deleted, List<TrashEntry> entries,
        List<string> lost)
    {
        deleted.Add(file.ToDeleted());
        if (TrashLayout.Find(file.FolderPath, key, name) is { } found && LibraryPathGuard.Resolve([file.FolderPath], found) is not null)
            entries.Add(Entry(file, found, now));
        else
            lost.Add(file.Path);
    }

    private static TrashEntry Entry(CleanupSetFile file, string trashPath, DateTimeOffset now) => new()
    {
        LibraryFolderId = file.FolderId, ItemId = file.ItemId, MediaFileId = file.MediaFileId,
        Title = file.Title.Length > TrashEntry.MaxTitleLength ? file.Title[..TrashEntry.MaxTitleLength] : file.Title,
        OriginalPath = file.Path, TrashPath = trashPath, Size = file.Size, DeletedAt = now,
    };
}
