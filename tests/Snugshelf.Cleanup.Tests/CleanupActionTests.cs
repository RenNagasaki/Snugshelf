using Snugshelf.Cleanup.Actions;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Tests;

/// <summary>Bausteine der Aktionen (M4 Welle 0b): Pfadprüfung der Sicherheitsnetze und Auswahl der Aktion.</summary>
public sealed class CleanupActionTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "snugshelf-guard-" + Guid.NewGuid().ToString("N"));

    public CleanupActionTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "movies", "Film (2020)"));
        File.WriteAllText(Path.Combine(_root, "movies", "Film (2020)", "film.mkv"), "x");
        Directory.CreateDirectory(Path.Combine(_root, "elsewhere"));
        File.WriteAllText(Path.Combine(_root, "elsewhere", "secret.mkv"), "x");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Movies => Path.Combine(_root, "movies");

    [Fact]
    public void Paths_under_a_library_folder_resolve()
    {
        var file = Path.Combine(Movies, "Film (2020)", "film.mkv");
        Assert.Equal(file, LibraryPathGuard.Resolve([Movies], file));
        Assert.Equal(file, LibraryPathGuard.Resolve([Path.Combine(_root, "other"), Movies + "/"], file));
    }

    [Theory]
    [InlineData("relative/film.mkv")]
    [InlineData("")]
    public void Relative_or_empty_paths_are_refused(string path) => Assert.Null(LibraryPathGuard.Resolve([Movies], path));

    [Fact]
    public void Traversal_the_folder_itself_and_neighbours_are_refused()
    {
        Assert.Null(LibraryPathGuard.Resolve([Movies], Movies + "/../elsewhere/secret.mkv"));
        Assert.Null(LibraryPathGuard.Resolve([Movies], Movies));
        Assert.Null(LibraryPathGuard.Resolve([Movies], Movies + "-2/film.mkv"));
        Assert.Null(LibraryPathGuard.Resolve([Movies], Path.Combine(_root, "elsewhere", "secret.mkv")));
    }

    [Fact]
    public void A_symlink_below_the_folder_is_refused()
    {
        var link = Path.Combine(Movies, "link");
        Directory.CreateSymbolicLink(link, Path.Combine(_root, "elsewhere"));
        Assert.Null(LibraryPathGuard.Resolve([Movies], Path.Combine(link, "secret.mkv")));
        File.CreateSymbolicLink(Path.Combine(Movies, "Film (2020)", "alias.mkv"), Path.Combine(_root, "elsewhere", "secret.mkv"));
        Assert.Null(LibraryPathGuard.Resolve([Movies], Path.Combine(Movies, "Film (2020)", "alias.mkv")));
    }

    [Fact]
    public async Task The_last_registered_action_wins_and_missing_ones_are_unavailable()
    {
        var registry = new CleanupActionRegistry([new UnavailableCleanupAction(CleanupAction.NotifyOnly), new NotifyOnlyCleanupAction()]);
        Assert.IsType<NotifyOnlyCleanupAction>(registry.For(CleanupAction.NotifyOnly));
        var missing = registry.For(CleanupAction.DeleteFiles);
        var context = new CleanupArmContext(new CleanupRule { Name = "r", NameKey = "R" }, CleanupConditions.Empty, [], []);
        Assert.Equal(CleanupErrors.ActionUnavailable, await missing.CheckArmAsync(context, Ct));
        var result = await missing.ExecuteStepAsync(new CleanupExecution(Guid.Empty, Guid.Empty, null, Guid.Empty, CleanupScope.Movie, CleanupStep.None, []),
            new CleanupPlan([], 0), Ct);
        Assert.Equal(CleanupErrors.ActionUnavailable, result.FailedCode);
    }
}
