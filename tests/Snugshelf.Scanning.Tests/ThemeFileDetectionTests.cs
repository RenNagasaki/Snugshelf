using Snugshelf.Scanning.Discovery;

namespace Snugshelf.Scanning.Tests;

/// <summary>Detection of changed movie theme files by the scan (D155 (c)).</summary>
public sealed class ThemeFileDetectionTests : IDisposable
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "lib");
    private static readonly string Collection = Path.Combine(Root, "Pirates Collection");
    private static readonly string Movie = Path.Combine(Collection, "Pirates (2003)");
    private static readonly string MovieFile = Path.Combine(Movie, "Pirates (2003).mkv");
    private static readonly Guid MovieId = Guid.CreateVersion7();

    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("snugshelf-theme-scan");

    public void Dispose() => _temp.Delete(recursive: true);

    private static List<Guid> Changed(MovieThemeState movie, Dictionary<string, ThemeFileEntry[]?> folders, Func<string, bool>? inScope = null) =>
        ThemeFileDetection.Changed([movie], [Root], inScope ?? (_ => true),
            folder => folders.TryGetValue(folder, out var themes) ? themes : []);

    [Theory]
    [InlineData("theme.mp3", true)]
    [InlineData("Theme.OGG", true)]
    [InlineData("theme.m4a", true)]
    [InlineData("theme.wav", false)]
    [InlineData("theme.mp3.part", false)]
    [InlineData("maintheme.mp3", false)]
    [InlineData("theme.de.mp3", true)]
    [InlineData("Theme.JA.ogg", true)]
    [InlineData("theme.deu.mp3", false)]
    [InlineData("theme.xx.mp3", false)]
    [InlineData("theme..mp3", false)]
    [InlineData("theme.de.wav", false)]
    public void Theme_file_names(string name, bool expected) => Assert.Equal(expected, ThemeFileDetection.IsThemeFile(name));

    [Fact]
    public void A_new_theme_in_the_collection_folder_marks_the_movie()
    {
        var theme = new ThemeFileEntry(Path.Combine(Collection, "theme.mp3"), 10);

        Assert.Equal([MovieId], Changed(new MovieThemeState(MovieId, MovieFile, []), new() { [Collection] = [theme] }));
    }

    [Fact]
    public void A_theme_in_the_library_root_is_ignored()
    {
        var loose = Path.Combine(Root, "Heat (1995)", "Heat (1995).mkv");
        var rootTheme = new ThemeFileEntry(Path.Combine(Root, "theme.mp3"), 10);

        Assert.Empty(Changed(new MovieThemeState(MovieId, loose, []), new() { [Root] = [rootTheme] }));
    }

    [Fact]
    public void Movie_folders_never_leave_the_library()
    {
        Assert.Equal([Movie, Collection], ThemeFileDetection.MovieFolders(MovieFile, [Root]));
        Assert.Equal([Path.Combine(Root, "Heat (1995)")], ThemeFileDetection.MovieFolders(Path.Combine(Root, "Heat (1995)", "Heat.mkv"), [Root]));
        Assert.Equal([Root], ThemeFileDetection.MovieFolders(Path.Combine(Root, "Heat (1995).mkv"), [Root]));
    }

    [Fact]
    public void An_unchanged_theme_marks_nothing_a_changed_size_or_a_deleted_file_does()
    {
        var path = Path.Combine(Collection, "theme.mp3");
        var stored = new MovieThemeState(MovieId, MovieFile, [new StoredLocalTheme(null, path, 10)]);

        Assert.Empty(Changed(stored, new() { [Collection] = [new ThemeFileEntry(path, 10)] }));
        Assert.Equal([MovieId], Changed(stored, new() { [Collection] = [new ThemeFileEntry(path, 11)] }));
        Assert.Equal([MovieId], Changed(stored, new()));
    }

    [Fact]
    public void A_theme_in_the_movie_folder_replaces_the_collection_theme_and_mp3_wins_over_ogg()
    {
        var collectionTheme = Path.Combine(Collection, "theme.mp3");
        var stored = new MovieThemeState(MovieId, MovieFile, [new StoredLocalTheme(null, collectionTheme, 10)]);
        var folders = new Dictionary<string, ThemeFileEntry[]?>
        {
            [Movie] = [new ThemeFileEntry(Path.Combine(Movie, "theme.ogg"), 4), new ThemeFileEntry(Path.Combine(Movie, "theme.mp3"), 5)],
            [Collection] = [new ThemeFileEntry(collectionTheme, 10)],
        };

        Assert.Equal([MovieId], Changed(stored, folders));
        Assert.Empty(Changed(new MovieThemeState(MovieId, MovieFile, [new StoredLocalTheme(null, Path.Combine(Movie, "theme.mp3"), 5)]), folders));
    }

    [Fact]
    public void An_added_language_file_next_to_theme_mp3_marks_the_movie_and_the_same_set_does_not()
    {
        var plain = Path.Combine(Movie, "theme.mp3");
        var german = Path.Combine(Movie, "theme.de.mp3");
        var stored = new MovieThemeState(MovieId, MovieFile, [new StoredLocalTheme(null, plain, 10)]);
        var folders = new Dictionary<string, ThemeFileEntry[]?>
        {
            [Movie] = [new ThemeFileEntry(plain, 10), new ThemeFileEntry(german, 12)],
        };

        Assert.Equal([MovieId], Changed(stored, folders));
        var both = new MovieThemeState(MovieId, MovieFile, [new StoredLocalTheme("de", german, 12), new StoredLocalTheme(null, plain, 10)]);
        Assert.Empty(Changed(both, folders));
        // The German file gone again: the stored set has one row too many.
        Assert.Equal([MovieId], Changed(both, new() { [Movie] = [new ThemeFileEntry(plain, 10)] }));
    }

    [Fact]
    public void Pick_gives_one_file_per_language_of_the_first_folder_with_any()
    {
        var folders = new Dictionary<string, ThemeFileEntry[]?>
        {
            [Movie] = [new ThemeFileEntry(Path.Combine(Movie, "theme.de.ogg"), 1), new ThemeFileEntry(Path.Combine(Movie, "theme.DE.m4a"), 2)],
            [Collection] = [new ThemeFileEntry(Path.Combine(Collection, "theme.mp3"), 3)],
        };

        var (known, themes) = ThemeFileDetection.Pick([Movie, Collection], f => folders[f]);

        Assert.True(known);
        Assert.Equal([("de", new ThemeFileEntry(Path.Combine(Movie, "theme.DE.m4a"), 2))], themes);
    }

    [Fact]
    public void Movies_outside_the_scanned_folders_and_with_an_unreadable_folder_are_left_alone()
    {
        var theme = new ThemeFileEntry(Path.Combine(Collection, "theme.mp3"), 10);
        var movie = new MovieThemeState(MovieId, MovieFile, []);

        Assert.Empty(Changed(movie, new() { [Collection] = [theme] }, _ => false));
        Assert.Empty(Changed(movie, new() { [Movie] = null, [Collection] = [theme] }));
    }

    [Fact]
    public void Read_folder_finds_theme_files_in_any_case_and_an_absent_folder_is_empty()
    {
        var folder = _temp.FullName;
        File.WriteAllBytes(Path.Combine(folder, "Theme.MP3"), new byte[6]);
        File.WriteAllBytes(Path.Combine(folder, "theme.wav"), new byte[2]);
        File.WriteAllBytes(Path.Combine(folder, "movie.mkv"), new byte[2]);

        var found = ThemeFileDetection.ReadFolder(folder);

        Assert.Equal([new ThemeFileEntry(Path.Combine(folder, "Theme.MP3"), 6)], found);
        Assert.Empty(ThemeFileDetection.ReadFolder(Path.Combine(folder, "gone"))!);
    }
}
