using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Actions.Files;
using Snugshelf.Cleanup.Actions.Trash;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Cleanup.Actions;

/// <summary>
/// <c>DeleteFiles</c> und <c>MoveToTrash</c> (Plan <c>m4-actions</c>) auf echtem temporärem Dateisystem und beiden Providern,
/// ausgeführt nur über die Schritt-Schleife <c>CleanupStepLoop</c>: Sicherheitsnetze (Pfad, Symlink, Mount), Retry und
/// Papierkorb je Ordner.
/// </summary>
public sealed class FileActionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<ScanJobParameters>> CleanupScansAsync(ActionFixture f)
    {
        await using var db = await f.ContextAsync();
        var rows = await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.Scan && j.TargetId == f.LibraryId).Select(j => j.Parameters).ToListAsync(Ct);
        return [.. rows.Select(p => JsonSerializer.Deserialize<ScanJobParameters>(p, JobJson.Options)!).Where(p => p.DeletedFileIds is { Count: > 0 })];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task DeleteFiles_removes_files_and_empty_folders_but_never_the_library_folder(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film (2020)/Extras/film.mkv"), (0, "Film (2020)/film.srt"));
        var neighbour = Path.Combine(f.Folders[0].Path, "Other (2021)", "other.mkv");
        ActionFixture.Write(neighbour, "keep");
        var execution = await f.ExecutingAsync(itemId);

        var result = await f.RunAsync(execution);

        Assert.True(result.Succeeded, result.FailedCode);
        Assert.All(files, file => Assert.False(File.Exists(file.Path)));
        Assert.False(Directory.Exists(Path.Combine(f.Folders[0].Path, "Film (2020)")));
        Assert.True(Directory.Exists(f.Folders[0].Path));
        Assert.True(File.Exists(neighbour));
        var candidate = await f.CandidateAsync(execution.CandidateId);
        Assert.Equal((CleanupCandidateState.Deleted, CleanupStep.Done), (candidate.State, candidate.Step));
        Assert.Equal(files.Select(x => x.Id).Order(), CleanupFiles.Read(candidate.FilesDeleted).Select(d => d.MediaFileId).Order());
        Assert.Equal(files.Sum(x => x.Size), candidate.Bytes);
        // Der Teil-Scan bekommt alle gelöschten Dateien, damit der Scanner sie ohne Frist entfernt.
        var scan = Assert.Single(await CleanupScansAsync(f));
        Assert.Equal(files.Select(x => x.Id).Order(), scan.DeletedFileIds!.Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task DeleteFiles_reports_the_sizes_it_deleted(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var size = new FileInfo(files[0].Path).Length;
        var execution = await f.ExecutingAsync(itemId);

        var plan = await f.Action.PrepareAsync(execution, Ct);
        var result = await f.RunAsync(execution);

        Assert.Equal((size, 1), (plan.Bytes, plan.Files.Count));
        Assert.Equal(size, Assert.Single(result.FilesDeleted).Size);
        Assert.Equal(size, (await f.CandidateAsync(execution.CandidateId)).Bytes);
        // Der Bibliotheksordner bleibt, auch wenn er danach leer ist.
        Assert.True(Directory.Exists(f.Folders[0].Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Folders[0].Path));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_symlink_below_the_folder_fails_with_path_outside_and_deletes_nothing(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var outside = Path.Combine(f.Host.Folder("outside"), "secret.mkv");
        ActionFixture.Write(outside, "secret");
        var link = Path.Combine(f.Folders[0].Path, "Link");
        Directory.CreateSymbolicLink(link, Path.GetDirectoryName(outside)!);
        await using (var db = await f.ContextAsync())
        {
            var version = await db.MediaFiles.Where(m => m.Id == files[0].Id).Select(m => m.MediaVersionId).SingleAsync(Ct);
            db.MediaFiles.Add(new MediaFile { MediaVersionId = version, Path = Path.Combine(link, "secret.mkv"), MTime = DateTimeOffset.UtcNow, Size = 6 });
            await db.SaveChangesAsync(Ct);
        }
        var execution = await f.ExecutingAsync(itemId);

        var result = await f.RunAsync(execution);

        Assert.Equal((false, CleanupErrors.PathOutside), (result.Succeeded, result.FailedCode));
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(files[0].Path));
        Assert.Equal(CleanupCandidateState.Failed, (await f.CandidateAsync(execution.CandidateId)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Path_traversal_fails_and_deletes_nothing(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var outside = Path.Combine(f.Host.Folder("outside"), "secret.mkv");
        ActionFixture.Write(outside, "secret");
        await using (var db = await f.ContextAsync())
        {
            var file = await db.MediaFiles.SingleAsync(m => m.Id == files[0].Id, Ct);
            file.Path = f.Folders[0].Path + "/../outside/secret.mkv";
            await db.SaveChangesAsync(Ct);
        }
        var execution = await f.ExecutingAsync(itemId);

        var result = await f.RunAsync(execution);

        Assert.Equal((false, CleanupErrors.PathOutside), (result.Succeeded, result.FailedCode));
        Assert.True(File.Exists(outside));
        Assert.Empty(result.FilesDeleted);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_library_folder_fails_with_mount_missing(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        var (itemId, _) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var execution = await f.ExecutingAsync(itemId);
        Directory.Delete(f.Folders[0].Path, recursive: true);

        var result = await f.RunAsync(execution);

        Assert.Equal((false, CleanupErrors.MountMissing), (result.Succeeded, result.FailedCode));
        Assert.Empty(await f.TrashAsync());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_retry_after_partial_deletion_continues_with_the_rest_without_deviation(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"), (0, "Film/b.mkv"));
        var execution = await f.ExecutingAsync(itemId);
        // Erster Versuch hat a gelöscht und gespeichert, dann kam der Abbruch (FilesDeleting, a in FilesDeleted).
        var first = new CleanupDeletedFile(files[0].Id, files[0].Path, 9);
        File.Delete(files[0].Path);
        await using (var db = await f.ContextAsync())
        {
            var candidate = await db.CleanupCandidates.SingleAsync(c => c.Id == execution.CandidateId, Ct);
            candidate.Step = CleanupStep.FilesDeleting;
            candidate.FilesDeleted = CleanupFiles.Write([first]);
            await db.SaveChangesAsync(Ct);
        }
        var retry = execution with { Step = CleanupStep.FilesDeleting, FilesDeleted = [first] };

        var plan = await f.Action.PrepareAsync(retry, Ct);
        var result = await f.RunAsync(retry);

        Assert.Equal([files[1].Id], plan.Files.Select(p => p.MediaFileId));
        Assert.True(result.Succeeded, result.FailedCode);
        Assert.Equal(files.Select(x => x.Id).Order(), result.FilesDeleted.Select(d => d.MediaFileId).Order());
        Assert.False(File.Exists(files[1].Path));
        Assert.Equal(CleanupCandidateState.Deleted, (await f.CandidateAsync(execution.CandidateId)).State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Access_denied_while_deleting_fails_with_file_access_denied(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.DeleteFiles);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var execution = await f.ExecutingAsync(itemId);
        f.Files.DeleteFault = LibraryFileResult.AccessDenied;

        var result = await f.RunAsync(execution);

        Assert.Equal((false, CleanupErrors.FileAccessDenied), (result.Succeeded, result.FailedCode));
        Assert.True(File.Exists(files[0].Path));
        Assert.Equal(CleanupErrors.FileAccessDenied, (await f.CandidateAsync(execution.CandidateId)).LastError);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task MoveToTrash_moves_into_the_trash_of_the_folder_each_file_lies_in(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.MoveToTrash, folderCount: 2);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film (2020)/film.mkv"), (1, "Film (2020)/film.srt"));
        var execution = await f.ExecutingAsync(itemId);
        var contents = files.Select(x => File.ReadAllText(x.Path)).ToList();

        var result = await f.RunAsync(execution);

        Assert.True(result.Succeeded, result.FailedCode);
        var entries = await f.TrashAsync();
        Assert.Equal(2, entries.Count);
        for (var i = 0; i < 2; i++)
        {
            var entry = entries.Single(e => e.MediaFileId == files[i].Id);
            var expected = TrashLayout.Target(f.Folders[i].Path, entry.DeletedAt, TrashLayout.Key(execution.CandidateId, files[i].Id), Path.GetFileName(files[i].Path));
            Assert.Equal((f.Folders[i].Id, files[i].Path, expected, "Film"), (entry.LibraryFolderId, entry.OriginalPath, entry.TrashPath, entry.Title));
            Assert.Equal((execution.CandidateId, (Guid?)itemId), (entry.CandidateId, entry.ItemId));
            Assert.False(File.Exists(files[i].Path));
            Assert.Equal(contents[i], File.ReadAllText(entry.TrashPath));
            Assert.StartsWith(f.Folders[i].Path + "/.snugshelf-trash/", entry.TrashPath, StringComparison.Ordinal);
        }
        var candidate = await f.CandidateAsync(execution.CandidateId);
        Assert.Equal(CleanupCandidateState.Deleted, candidate.State);
        await using var db = await f.ContextAsync();
        Assert.True(await db.CleanupAuditEntries.AnyAsync(a => a.Action == CleanupAuditAction.Trashed && a.CandidateId == execution.CandidateId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Exdev_fails_the_candidate_and_leaves_the_source_untouched(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var execution = await f.ExecutingAsync(itemId);
        var content = File.ReadAllText(files[0].Path);
        f.Files.RenameFault = LibraryFileResult.CrossDevice;

        var result = await f.RunAsync(execution);

        Assert.Equal((false, CleanupErrors.Exdev), (result.Succeeded, result.FailedCode));
        Assert.Equal(content, File.ReadAllText(files[0].Path));
        Assert.Empty(await f.TrashAsync());
        Assert.Empty(result.FilesDeleted);
        Assert.Equal((CleanupCandidateState.Failed, CleanupErrors.Exdev), ((await f.CandidateAsync(execution.CandidateId)).State, (await f.CandidateAsync(execution.CandidateId)).LastError));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_crash_after_the_move_and_before_the_commit_ends_with_exactly_one_entry(DatabaseKind kind)
    {
        // Re-Review R-H4: Der erste Versuch verschiebt (Aktion direkt, nichts gespeichert), der Retry findet das Ziel wieder.
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var execution = await f.ExecutingAsync(itemId);
        var plan = await f.Action.PrepareAsync(execution, Ct);
        var lost = await f.Action.ExecuteStepAsync(execution, plan, Ct);
        var moved = Assert.Single(lost.TrashEntries).TrashPath;
        Assert.True(File.Exists(moved));
        Assert.Empty(await f.TrashAsync());

        var result = await f.Loop().ExecuteAsync(f.Action, execution, plan, Ct);

        Assert.True(result.Succeeded, result.FailedCode);
        var entry = Assert.Single(await f.TrashAsync());
        Assert.Equal((files[0].Id, moved, files[0].Path), (entry.MediaFileId, entry.TrashPath, entry.OriginalPath));
        Assert.True(File.Exists(moved));
        await using var db = await f.ContextAsync();
        Assert.False(await db.AdminNotices.AnyAsync(n => n.Code == CleanupErrors.TrashNotFound, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_vanished_file_that_is_not_in_the_trash_counts_as_deleted_with_a_notice(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var execution = await f.ExecutingAsync(itemId);
        File.Delete(files[0].Path);

        var result = await f.RunAsync(execution);

        Assert.True(result.Succeeded, result.FailedCode);
        Assert.Equal([files[0].Id], result.FilesDeleted.Select(d => d.MediaFileId));
        Assert.Empty(await f.TrashAsync());
        await using var db = await f.ContextAsync();
        var notice = await db.AdminNotices.SingleAsync(n => n.Code == CleanupErrors.TrashNotFound, Ct);
        Assert.Contains(files[0].Path, notice.Message, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_same_file_twice_on_one_day_gives_two_entries_and_overwrites_nothing(DatabaseKind kind)
    {
        await using var f = await ActionFixture.StartAsync(kind, postgres, CleanupAction.MoveToTrash);
        var (itemId, files) = await f.AddMovieAsync("Film", (0, "Film/a.mkv"));
        var first = await f.ExecutingAsync(itemId);
        Assert.True((await f.RunAsync(first)).Succeeded);
        var firstEntry = Assert.Single(await f.TrashAsync());
        // *arr lädt dieselbe Datei neu, ein neuer Kandidat verschiebt sie am selben Tag wieder.
        ActionFixture.Write(files[0].Path, "second copy");
        var second = await f.ExecutingAsync(itemId);

        Assert.True((await f.RunAsync(second)).Succeeded);

        var entries = await f.TrashAsync();
        Assert.Equal(2, entries.Count);
        Assert.NotEqual(entries[0].TrashPath, entries[1].TrashPath);
        Assert.Equal("FilmFilm/a.mkv", File.ReadAllText(firstEntry.TrashPath));
        Assert.Equal("second copy", File.ReadAllText(entries.Single(e => e.Id != firstEntry.Id).TrashPath));
    }
}
