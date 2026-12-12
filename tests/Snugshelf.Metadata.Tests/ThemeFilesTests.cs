using Snugshelf.Metadata.Themes;

namespace Snugshelf.Metadata.Tests;

/// <summary>Movie theme lookup (D155 (c)): the movie folder, then the collection folder, never a library root folder.</summary>
public sealed class ThemeFilesTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("snugshelf-themes");

    public void Dispose() => _root.Delete(recursive: true);

    private string Library => _root.FullName;

    private string Write(string relative, int size = 3)
    {
        var path = Path.Combine(Library, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    [Fact]
    public void Movie_folders_are_the_movie_folder_then_the_collection_folder()
    {
        var file = Path.Combine(Library, "Pirates Collection", "Pirates (2003)", "Pirates (2003).mkv");

        Assert.Equal(
            [Path.Combine(Library, "Pirates Collection", "Pirates (2003)"), Path.Combine(Library, "Pirates Collection")],
            ThemeFiles.MovieFolders(file, [Library]));
    }

    [Fact]
    public void Movie_folders_stop_before_a_library_root_folder()
    {
        var other = Path.Combine(Library, "other");
        var file = Path.Combine(Library, "Heat (1995)", "Heat (1995).mkv");

        Assert.Equal([Path.Combine(Library, "Heat (1995)")], ThemeFiles.MovieFolders(file, [other, Library]));
        // A loose file in the root: only the root itself, as before D155.
        Assert.Equal([Library], ThemeFiles.MovieFolders(Path.Combine(Library, "Heat (1995).mkv"), [Library]));
    }

    [Fact]
    public void The_movie_folder_wins_over_the_collection_folder_and_mp3_over_ogg()
    {
        var collectionTheme = Write("Pirates Collection/theme.mp3", 7);
        var movie = Path.Combine(Library, "Pirates Collection", "Pirates (2003)");
        Directory.CreateDirectory(movie);
        string[] folders = [movie, Path.Combine(Library, "Pirates Collection")];

        Assert.Equal(new LocalTheme(collectionTheme, 7), ThemeFiles.FindLocal(folders));

        Write("Pirates Collection/Pirates (2003)/theme.ogg", 5);
        var own = Write("Pirates Collection/Pirates (2003)/THEME.mp3", 4);
        Assert.Equal(new LocalTheme(own, 4), ThemeFiles.FindLocal(folders));
    }

    [Fact]
    public void No_theme_in_any_folder_or_a_missing_folder_gives_null()
    {
        Write("Heat (1995)/Heat (1995).mkv");
        Write("Heat (1995)/theme.wav");

        Assert.Null(ThemeFiles.FindLocal([Path.Combine(Library, "Heat (1995)"), Path.Combine(Library, "gone")]));
        Assert.Null(ThemeFiles.FindLocal(Array.Empty<string>()));
    }
}
