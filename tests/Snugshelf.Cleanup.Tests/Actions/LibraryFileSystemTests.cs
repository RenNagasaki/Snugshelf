using System.Runtime.Versioning;
using System.Text.Json;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Actions.Files;
using Snugshelf.Cleanup.Actions.Trash;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Tests.Actions;

/// <summary>
/// Dateisystem der Lösch-Aktionen (Plan <c>m4-actions</c>, Review H-7, Re-Review R-N8) auf echtem temporärem Dateisystem:
/// <c>renameat2(RENAME_NOREPLACE)</c> unter Linux bzw. <c>renamex_np(RENAME_EXCL)</c> unter macOS überschreibt nie, dazu
/// Aufbau des Papierkorbs und die Prüfungen beim Scharfschalten.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class LibraryFileSystemTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "snugshelf-fs-" + Guid.NewGuid().ToString("N"));

    private readonly LibraryFileSystem _files = new();

    public LibraryFileSystemTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var dir in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }

    private string Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Rename_moves_a_file_to_a_free_target()
    {
        var source = Write("a/film.mkv", "film");
        var target = Path.Combine(_root, "b", "film.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        var outcome = _files.RenameNoReplace(source, target);

        Assert.Equal(LibraryFileResult.Ok, outcome.Result);
        Assert.False(File.Exists(source));
        Assert.Equal("film", File.ReadAllText(target));
    }

    [Fact]
    public void Rename_onto_an_existing_file_fails_with_exists_and_changes_neither()
    {
        var source = Write("a/film.mkv", "new");
        var target = Write("b/film.mkv", "old");

        var outcome = _files.RenameNoReplace(source, target);

        Assert.Equal(LibraryFileResult.Exists, outcome.Result);
        Assert.Equal("new", File.ReadAllText(source));
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public void Rename_onto_a_dangling_symlink_fails_with_exists()
    {
        var source = Write("a/film.mkv", "new");
        var target = Path.Combine(_root, "link.mkv");
        File.CreateSymbolicLink(target, Path.Combine(_root, "nowhere.mkv"));

        Assert.Equal(LibraryFileResult.Exists, _files.RenameNoReplace(source, target).Result);
        Assert.Equal("new", File.ReadAllText(source));
        Assert.NotNull(new FileInfo(target).LinkTarget);
    }

    [Fact]
    public void Rename_of_a_missing_source_fails_with_not_found()
    {
        Assert.Equal(LibraryFileResult.NotFound, _files.RenameNoReplace(Path.Combine(_root, "missing.mkv"), Path.Combine(_root, "x.mkv")).Result);
        Assert.False(File.Exists(Path.Combine(_root, "x.mkv")));
    }

    [Fact]
    public void Delete_reports_missing_files_and_empty_directories_go_only_when_empty()
    {
        var file = Write("dir/sub/film.mkv", "x");
        Assert.False(_files.DeleteEmptyDirectory(Path.Combine(_root, "dir", "sub")));
        Assert.Equal(LibraryFileResult.Ok, _files.DeleteFile(file).Result);
        Assert.Equal(LibraryFileResult.NotFound, _files.DeleteFile(file).Result);
        Assert.True(_files.DeleteEmptyDirectory(Path.Combine(_root, "dir", "sub")));
        Assert.False(Directory.Exists(Path.Combine(_root, "dir", "sub")));
    }

    [Fact]
    public void A_folder_without_write_permission_counts_as_read_only()
    {
        // root umgeht Dateirechte (CI-Container), dort lässt sich der Fall nicht mit chmod nachstellen.
        Assert.SkipWhen(Environment.UserName == "root", "root ignores file permissions");
        var folder = Path.Combine(_root, "ro");
        Directory.CreateDirectory(folder);
        Assert.False(_files.IsReadOnly(folder));

        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        Assert.True(_files.IsReadOnly(folder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    [Fact]
    public void The_trash_layout_uses_stable_ids_and_is_found_again_on_any_day()
    {
        var candidate = Guid.Parse("0197a000-0000-7000-8000-000000000001");
        var file = Guid.Parse("0197a000-0000-7000-8000-000000000002");
        var key = TrashLayout.Key(candidate, file);
        var target = TrashLayout.Target(_root, new DateTimeOffset(2026, 11, 25, 23, 30, 0, TimeSpan.FromHours(-2)), key, "film.mkv");

        Assert.Equal($"{_root}/.snugshelf-trash/2026-11-26/0197a000000070008000000000000001-0197a000000070008000000000000002/film.mkv", target);
        Assert.Null(TrashLayout.Find(_root, key, "film.mkv"));
        Write($".snugshelf-trash/2026-11-24/{key}/film.mkv", "x");
        Assert.Equal($"{_root}/.snugshelf-trash/2026-11-24/{key}/film.mkv", TrashLayout.Find(_root, key, "film.mkv"));
        Assert.Null(TrashLayout.Find(_root, TrashLayout.Key(Guid.CreateVersion7(), file), "film.mkv"));
        Assert.True(TrashLayout.IsInTrash(target, _root));
        Assert.False(TrashLayout.IsInTrash(TrashLayout.Root(_root), _root));
        Assert.False(TrashLayout.IsInTrash(_root + "/Film/film.mkv", _root));
    }

    private sealed class FakeFolders(bool exists, bool readOnly) : ILibraryFileSystem
    {
        public bool FolderExists(string path) => exists;

        public bool IsReadOnly(string folder) => readOnly;

        public bool Exists(string path) => throw new NotSupportedException();

        public LibraryFileOutcome DeleteFile(string path) => throw new NotSupportedException();

        public LibraryFileOutcome CreateDirectory(string path) => throw new NotSupportedException();

        public bool DeleteEmptyDirectory(string path) => throw new NotSupportedException();

        public LibraryFileOutcome RenameNoReplace(string source, string target) => throw new NotSupportedException();
    }

    private static CleanupArmContext Context(CleanupConditionNode conditions) =>
        new(new CleanupRule { Name = "r", NameKey = "R" }, conditions, [], [new LibraryFolder { Path = "/media/movies" }]);

    private static CleanupConditionNode DiskFree() =>
        new(CleanupConditionOps.And, [new CleanupConditionNode(Field: CleanupConditionFields.DiskFreePercent, Op: "<", Value: JsonDocument.Parse("10").RootElement)]);

    [Theory]
    [InlineData(true, false, null)]
    [InlineData(true, true, CleanupErrors.RuleReadOnlyMount)]
    [InlineData(false, false, CleanupErrors.MountMissing)]
    public async Task Arming_checks_every_folder_for_both_file_actions(bool exists, bool readOnly, string? expected)
    {
        var files = new FakeFolders(exists, readOnly);
        var set = new CleanupFileSet(null!, files);
        ICleanupAction[] actions = [new DeleteFilesAction(set, files), new MoveToTrashAction(set, files, null!, TimeProvider.System)];

        foreach (var action in actions)
            Assert.Equal(expected, await action.CheckArmAsync(Context(CleanupConditions.Empty), Ct));
    }

    [Fact]
    public async Task MoveToTrash_cannot_be_armed_with_disk_free_percent_but_DeleteFiles_can()
    {
        var files = new FakeFolders(exists: true, readOnly: false);
        var set = new CleanupFileSet(null!, files);

        Assert.Equal(CleanupErrors.RuleActionInvalid, await new MoveToTrashAction(set, files, null!, TimeProvider.System).CheckArmAsync(Context(DiskFree()), Ct));
        Assert.Null(await new DeleteFilesAction(set, files).CheckArmAsync(Context(DiskFree()), Ct));
    }

    [Fact]
    public void MoveToTrash_holds_the_trash_lock_through_the_step_loop()
    {
        var files = new FakeFolders(exists: true, readOnly: false);
        Assert.Equal(["trash"], new MoveToTrashAction(new CleanupFileSet(null!, files), files, null!, TimeProvider.System).StepLockKeys);
        Assert.Empty(((ICleanupAction)new DeleteFilesAction(new CleanupFileSet(null!, files), files)).StepLockKeys);
    }
}
