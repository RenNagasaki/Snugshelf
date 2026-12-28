using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning;

namespace Snugshelf.IntegrationTests.Scanning;

/// <summary>
/// Scanner-Teil der Lösch-Regeln (M4 Welle 0c, D106 (6) und (7)) auf beiden Providern: selbst gelöschte Dateien aus der DB
/// gelten ohne Frist als entfernt und zählen nicht zum Massenverlust, auch im Teil-Scan ohne <c>DeletedFileIds</c>
/// (*arr-Webhook); Grabstein ohne Frist (zweiter Fall); Rückkehr aus dem Papierkorb ohne <c>ReactivatedAt</c>.
/// </summary>
public sealed class CleanupScanTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task RecordDeletedAsync(ScanHarness h, Guid libraryId, IEnumerable<MediaFile> files)
    {
        await using var db = await h.ContextAsync();
        var now = h.Time.GetUtcNow();
        foreach (var file in files)
        {
            var itemId = await db.MediaVersions.Where(v => v.Id == file.MediaVersionId).Select(v => v.ItemId).SingleAsync(Ct);
            db.CleanupCandidates.Add(new CleanupCandidate
            {
                ItemId = itemId, LibraryId = libraryId, State = CleanupCandidateState.Deleted, DeleteAt = now, Action = CleanupAction.DeleteFiles,
                FilesDeleted = CleanupFiles.Write([new CleanupDeletedFile(file.Id, file.Path, file.Size)]), CreatedAt = now, ChangedAt = now,
            });
        }
        await db.SaveChangesAsync(Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Self_deleted_files_are_removed_at_once_without_mass_loss(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        for (var i = 0; i < 61; i++)
            ScanHarness.Write(root, $"Movie {i} ({1990 + (i % 30)})/Movie {i} ({1990 + (i % 30)}).mkv");
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);

        // Ein Lauf löscht 60 Dateien und schreibt sie an die Kandidaten; der Voll-Scan danach liest sie aus der DB.
        List<MediaFile> files;
        await using (var db = await h.ContextAsync())
            files = await db.MediaFiles.AsNoTracking().OrderBy(f => f.Path).ToListAsync(Ct);
        var deleted = files.Take(60).ToList();
        await RecordDeletedAsync(h, library.Id, deleted);
        foreach (var file in deleted)
            Directory.Delete(Path.GetDirectoryName(file.Path)!, recursive: true);

        var summary = await h.ScanAsync(library.Id);

        Assert.Equal(60, summary.Missing);
        Assert.Equal(60, summary.ItemsRemoved);
        await using (var db = await h.ContextAsync())
        {
            Assert.Equal(60, await db.Items.CountAsync(i => i.LibraryId == library.Id && i.RemovedAt != null, Ct));
            Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == ScanErrors.MassLoss, Ct));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Partial_scan_without_ids_knows_them_from_the_db_and_tombstones_at_once(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var folder = Path.Combine(root, "Film (2010)");
        ScanHarness.Write(folder, "Film (2010) - 1080p.mkv");
        var uhd = ScanHarness.Write(folder, "Film (2010) - 4K.mkv", "longer video");
        var single = ScanHarness.Write(root, "Solo (2011)/Solo (2011).mkv");
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        List<MediaFile> files;
        await using (var db = await h.ContextAsync())
            files = await db.MediaFiles.AsNoTracking().Where(f => f.Path == uhd || f.Path == single).ToListAsync(Ct);
        Assert.Equal(2, files.Count);
        await RecordDeletedAsync(h, library.Id, files);
        File.Delete(uhd);
        File.Delete(single);

        // Teil-Scan wie vom *arr-Webhook: nur Ordner, keine DeletedFileIds.
        var summary = await h.Host.Services.GetRequiredService<LibraryScanner>().RunAsync(library.Id,
            new ScanJobParameters([folder, Path.GetDirectoryName(single)!], ScanTriggers.Webhook), _ => { }, Ct);

        Assert.Equal(1, summary.VersionsRemoved);
        Assert.Equal(1, summary.ItemsRemoved);
        await using (var db = await h.ContextAsync())
        {
            var film = await db.Items.SingleAsync(i => i.LibraryId == library.Id && i.Title.StartsWith("Film"), Ct);
            Assert.Null(film.RemovedAt);
            Assert.Equal(1, await db.MediaVersions.CountAsync(v => v.ItemId == film.Id && v.RemovedAt == null, Ct));
            Assert.NotNull((await db.Items.SingleAsync(i => i.LibraryId == library.Id && i.Title.StartsWith("Solo"), Ct)).RemovedAt);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task File_back_from_the_trash_lifts_removed_without_reactivation(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var path = ScanHarness.Write(root, "Solo (2011)/Solo (2011).mkv");
        var other = ScanHarness.Write(root, "Other (2012)/Other (2012).mkv");
        var library = await h.CreateLibraryAsync(VideoTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        MediaFile file, otherFile;
        Guid folderId;
        await using (var db = await h.ContextAsync())
        {
            file = await db.MediaFiles.AsNoTracking().SingleAsync(f => f.Path == path, Ct);
            otherFile = await db.MediaFiles.AsNoTracking().SingleAsync(f => f.Path == other, Ct);
            folderId = file.LibraryFolderId!.Value;
        }

        // In den Papierkorb (die Aktion verschiebt nur und meldet die Datei), Scan entfernt das Item sofort.
        await RecordDeletedAsync(h, library.Id, [file, otherFile]);
        var trash = Path.Combine(root, ".snugshelf-trash", "Solo (2011).mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(trash)!);
        File.Move(path, trash);
        File.Delete(other);
        await h.ScanAsync(library.Id);

        // Zurückholen: TrashEntry mit RestoredAt, Datei wieder da. Die andere Datei kommt ohne Papierkorb zurück.
        h.Time.Advance(TimeSpan.FromHours(1));
        await using (var db = await h.ContextAsync())
        {
            db.TrashEntries.Add(new TrashEntry
            {
                LibraryFolderId = folderId, MediaFileId = file.Id, OriginalPath = path, TrashPath = trash, Size = file.Size,
                DeletedAt = h.Time.GetUtcNow().AddHours(-1), RestoredAt = h.Time.GetUtcNow(),
            });
            await db.SaveChangesAsync(Ct);
        }
        File.Move(trash, path);
        ScanHarness.Write(root, "Other (2012)/Other (2012).mkv");
        var summary = await h.ScanAsync(library.Id);

        Assert.Equal(2, summary.ItemsReactivated);
        await using (var db = await h.ContextAsync())
        {
            var items = await db.Items.Where(i => i.LibraryId == library.Id).ToDictionaryAsync(i => i.Title, Ct);
            Assert.All(items.Values, i => Assert.Null(i.RemovedAt));
            Assert.Null(items.Single(i => i.Key.StartsWith("Solo", StringComparison.Ordinal)).Value.ReactivatedAt);
            Assert.NotNull(items.Single(i => i.Key.StartsWith("Other", StringComparison.Ordinal)).Value.ReactivatedAt);
        }
    }
}
