using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;

namespace Snugshelf.Cleanup.Actions.Files;

/// <summary>Eine Datei eines Kandidaten, kanonisch geprüft, mit ihrem Bibliotheksordner und dem Titel ihres Items.</summary>
public sealed record CleanupSetFile(Guid MediaFileId, Guid ItemId, string Title, string Path, long Size, Guid FolderId, string FolderPath)
{
    public CleanupDeletedFile ToDeleted() => new(MediaFileId, Path, Size);
}

/// <summary>Dateien eines Kandidaten oder der Grund, warum er sich nicht ausführen lässt.</summary>
public sealed record CleanupFileSetResult(IReadOnlyList<CleanupSetFile> Files, string? FailedCode = null, string? Message = null)
{
    public static CleanupFileSetResult Fail(string code, string message) => new([], code, message);
}

/// <summary>
/// Dateien eines Kandidaten für <c>DeleteFiles</c> und <c>MoveToTrash</c> (Plan <c>m4-actions</c> › Gemeinsam): die Version
/// bzw. das Item samt aller nicht entfernten Nachkommen (über <see cref="ItemHierarchy"/>), nur nicht entfernte Versionen.
/// Ohne die schon in <c>FilesDeleted</c> stehenden (Retry: genau die fehlen, keine Abweichung). Jeder Pfad über
/// <see cref="LibraryPathGuard.Resolve"/> (→ <c>cleanup.path_outside</c>), der Ordner der Datei muss da sein
/// (→ <c>cleanup.mount_missing</c>). Liest <c>Item</c> direkt (Titel, <c>RemovedAt</c>, Zeile in <c>ItemVisibilityTests</c>).
/// </summary>
public sealed class CleanupFileSet(IDbContextFactory<SnugshelfDbContext> contexts, ILibraryFileSystem files)
{
    public async Task<CleanupFileSetResult> LoadAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var folders = await db.LibraryFolders.AsNoTracking().Where(f => f.LibraryId == execution.LibraryId)
            .Select(f => new { f.Id, f.Path }).ToListAsync(cancellationToken).ConfigureAwait(false);

        List<Guid> itemIds = [execution.ItemId];
        if (execution.MediaVersionId is null)
        {
            var hierarchy = await ItemHierarchy.LoadAsync(db, [execution.ItemId], cancellationToken).ConfigureAwait(false);
            itemIds.AddRange(hierarchy.Descendants(execution.ItemId));
        }
        var titles = await db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id) && (i.Id == execution.ItemId || i.RemovedAt == null))
            .Select(i => new { i.Id, i.Title }).ToDictionaryAsync(i => i.Id, i => i.Title, cancellationToken).ConfigureAwait(false);
        var live = titles.Keys.ToList();
        var versions = db.MediaVersions.AsNoTracking().Where(v => live.Contains(v.ItemId));
        versions = execution.MediaVersionId is { } versionId ? versions.Where(v => v.Id == versionId) : versions.Where(v => v.RemovedAt == null);
        var rows = await (from file in db.MediaFiles.AsNoTracking()
                          join version in versions on file.MediaVersionId equals version.Id
                          orderby file.Path
                          select new { file.Id, file.Path, file.Size, version.ItemId }).ToListAsync(cancellationToken).ConfigureAwait(false);

        var done = execution.FilesDeleted.Select(f => f.MediaFileId).ToHashSet();
        var roots = folders.Select(f => (f.Id, Root: ArrPaths.NormalizeLocal(f.Path))).Where(f => f.Root is not null).ToList();
        var result = new List<CleanupSetFile>();
        foreach (var row in rows.Where(r => !done.Contains(r.Id)))
        {
            if (LibraryPathGuard.Resolve([.. folders.Select(f => f.Path)], row.Path) is not { } path)
                return CleanupFileSetResult.Fail(CleanupErrors.PathOutside, $"{row.Path} is not below a folder of the library or crosses a symlink.");
            var folder = roots.Where(f => ArrPaths.IsUnder(path, f.Root!)).MaxBy(f => f.Root!.Length);
            if (!files.FolderExists(folder.Root!))
                return CleanupFileSetResult.Fail(CleanupErrors.MountMissing, $"The library folder {folder.Root} is missing.");
            result.Add(new CleanupSetFile(row.Id, row.ItemId, titles.GetValueOrDefault(row.ItemId, string.Empty), path, row.Size, folder.Id, folder.Root!));
        }
        return new CleanupFileSetResult(result);
    }

    /// <summary>Plan aus den übrigen Dateien (Bytes für <c>MaxBytesPerRun</c>) oder der Fehler des Kandidaten.</summary>
    public async Task<CleanupPlan> PlanAsync(CleanupExecution execution, CancellationToken cancellationToken)
    {
        var set = await LoadAsync(execution, cancellationToken).ConfigureAwait(false);
        return set.FailedCode is { } code
            ? CleanupPlan.Fail(code, set.Message ?? code)
            : new CleanupPlan([.. set.Files.Select(f => new CleanupPlannedFile(f.MediaFileId, f.Path, f.Size))], set.Files.Sum(f => f.Size));
    }
}
