using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions.Files;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Notices;

namespace Snugshelf.Cleanup.Actions.Trash;

/// <summary>
/// <c>trash-purge</c> (DELETION_RULES §Aktionen und „Nach einem Restore“, D52, D54, Plan <c>m4-actions</c>) unter dem Lock
/// <c>trash</c>. Mit <see cref="TrashPurgeJobParameters.EntryId"/> genau dieser Eintrag (<c>DELETE /cleanup/trash/{id}</c>),
/// sonst nächtlich je vorhandenem Bibliotheksordner: erst Abgleich mit <c>.snugshelf-trash</c> (Zeile ohne Datei →
/// <c>PurgedAt</c>, Datei ohne Zeile → nie löschen, Hinweis <c>cleanup.trash_orphaned</c> mit Pfad und Zahl), dann Einträge
/// über <c>Cleanup:TrashRetentionDays</c> löschen, zuletzt leere Datums- und Schlüsselordner. Ein fehlender Ordner (Mount
/// weg) wird übersprungen, seine Zeilen bleiben. Audit <c>TrashPurged</c> mit <c>trashEntryId</c> und <c>path</c>.
/// </summary>
public sealed class TrashPurgeJobHandler(
    IDbContextFactory<SnugshelfDbContext> contexts, IJobLock locks, ILibraryFileSystem files, ILibraryVolumes volumes, IServiceProvider services, TimeProvider time) : IJobHandler
{
    /// <summary>So viele Pfade nennt der Hinweis über Dateien ohne Zeile höchstens.</summary>
    public const int NoticePathLimit = 10;

    public string Kind => JobKinds.TrashPurge;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parameters = context.ReadParameters<TrashPurgeJobParameters>() ?? new TrashPurgeJobParameters();
        await using var held = await locks.AcquireAsync(JobLockKeys.Trash, cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var counters = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["purged"] = 0, ["missing"] = 0, ["orphaned"] = 0, ["failed"] = 0, ["skipped-folders"] = 0,
        };
        try
        {
            if (parameters.EntryId is { } entryId)
                await PurgeOneAsync(db, entryId, now, counters, cancellationToken).ConfigureAwait(false);
            else
                await PurgeAllAsync(db, now, counters, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Gelöschte Dateien sind weg: ihre Zeilen immer speichern, auch beim Abbruch (wie R-B1).
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            context.SetResult(counters);
        }
    }

    private async Task PurgeOneAsync(SnugshelfDbContext db, Guid entryId, DateTimeOffset now, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        var entry = await db.TrashEntries.SingleOrDefaultAsync(e => e.Id == entryId, cancellationToken).ConfigureAwait(false)
            ?? throw new JobFailedException(CleanupErrors.TrashNotFound, "The trash entry does not exist.");
        if (entry.RestoredAt is not null || entry.PurgedAt is not null)
            throw new JobFailedException(CleanupErrors.TrashDone, "The entry was already restored or purged.");
        var folder = await db.LibraryFolders.AsNoTracking().SingleAsync(f => f.Id == entry.LibraryFolderId, cancellationToken).ConfigureAwait(false);
        if (LocalPaths.NormalizeLocal(folder.Path) is not { } root || !volumes.Exists(root))
            throw new JobFailedException(CleanupErrors.MountMissing, $"The library folder {folder.Path} is missing.");
        if (Purge(db, entry, root, now, counters) is { } code)
            throw new JobFailedException(code, $"{entry.TrashPath} could not be deleted.");
    }

    private async Task PurgeAllAsync(SnugshelfDbContext db, DateTimeOffset now, Dictionary<string, long> counters, CancellationToken cancellationToken)
    {
        var retention = services.GetRequiredService<SnugshelfSettings>().Cleanup.TrashRetentionDays;
        var due = now.AddDays(-retention);
        var folders = await db.LibraryFolders.AsNoTracking().OrderBy(f => f.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var folder in folders)
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            if (LocalPaths.NormalizeLocal(folder.Path) is not { } root || !volumes.Exists(root))
            {
                counters["skipped-folders"]++;
                continue;
            }
            var open = await db.TrashEntries.Where(e => e.LibraryFolderId == folder.Id && e.RestoredAt == null && e.PurgedAt == null)
                .OrderBy(e => e.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

            // Abgleich: Zeile ohne Datei → PurgedAt (D52).
            foreach (var entry in open.Where(e => !files.Exists(e.TrashPath)))
            {
                entry.PurgedAt = now;
                Audit(db, entry, now, missing: true);
                counters["missing"]++;
            }

            // Datei ohne Zeile → nie löschen, nur melden.
            var known = open.Select(e => LocalPaths.NormalizeLocal(e.TrashPath)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var orphans = TrashFiles(root).Where(p => !known.Contains(p)).ToList();
            if (orphans.Count > 0)
            {
                counters["orphaned"] += orphans.Count;
                await AdminNoticeService.UpsertAsync(db, AdminNoticeSeverity.Warning, CleanupErrors.TrashOrphaned, folder.Id.ToString("D"),
                    $"{orphans.Count} file(s) in {TrashLayout.Root(root)} have no trash entry and are left alone: "
                    + string.Join(", ", orphans.Take(NoticePathLimit)), now, cancellationToken).ConfigureAwait(false);
            }

            foreach (var entry in open.Where(e => e.PurgedAt is null && e.DeletedAt <= due))
            {
                if (cancellationToken.IsCancellationRequested)
                    break;
                Purge(db, entry, root, now, counters);
            }
            RemoveEmptyDirectories(root);
        }
    }

    /// <summary>Löscht die Datei eines Eintrags (fehlt sie schon, zählt das als geleert). Fehlercode oder <c>null</c>.</summary>
    private string? Purge(SnugshelfDbContext db, TrashEntry entry, string root, DateTimeOffset now, Dictionary<string, long> counters)
    {
        var path = LibraryPathGuard.Resolve([root], entry.TrashPath);
        if (path is null || !TrashLayout.IsInTrash(path, root))
        {
            counters["failed"]++;
            return CleanupErrors.PathOutside;
        }
        var outcome = files.DeleteFile(path);
        if (!outcome.Ok && outcome.Result != LibraryFileResult.NotFound)
        {
            counters["failed"]++;
            return CleanupArmChecks.Code(outcome.Result);
        }
        entry.PurgedAt = now;
        Audit(db, entry, now, missing: outcome.Result == LibraryFileResult.NotFound);
        counters[outcome.Ok ? "purged" : "missing"]++;
        TrashCleanup.RemoveEmptyParents(files, path, root);
        return null;
    }

    private static void Audit(SnugshelfDbContext db, TrashEntry entry, DateTimeOffset now, bool missing)
    {
        var detail = new JsonObject { ["trashEntryId"] = entry.Id.ToString("D"), ["path"] = entry.TrashPath };
        if (missing)
            detail["missing"] = true;
        CleanupAudit.Add(db, CleanupAuditAction.TrashPurged, entry.ItemId, entry.CandidateId, null, null, now, detail, missing ? 0 : entry.Size);
    }

    /// <summary>Alle Dateien unter <c>.snugshelf-trash</c> (normalisiert), ohne Symlinks zu folgen und mit versteckten.</summary>
    private static IEnumerable<string> TrashFiles(string root)
    {
        var trash = TrashLayout.Root(root);
        if (!Directory.Exists(trash))
            return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(trash, "*", options).Select(LocalPaths.NormalizeLocal).OfType<string>();
    }

    /// <summary>Leere Ordner unter <c>.snugshelf-trash</c> (Schlüssel-, dann Datumsordner), nie den Papierkorb selbst.</summary>
    private void RemoveEmptyDirectories(string root)
    {
        var trash = TrashLayout.Root(root);
        if (!Directory.Exists(trash))
            return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };
        foreach (var dir in Directory.EnumerateDirectories(trash, "*", options).OrderByDescending(d => d.Length).ToList())
            files.DeleteEmptyDirectory(dir);
    }
}
