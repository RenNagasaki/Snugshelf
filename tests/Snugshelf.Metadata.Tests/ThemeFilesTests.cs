using Snugshelf.Core.Themes;
using Snugshelf.Metadata.Themes;

namespace Snugshelf.Metadata.Tests;

/// <summary>
/// Theme file rule and lookup (D155 (c), D162): names per language, one file per language, the movie folder, then the
/// collection folder, never a library root folder; cache names of source downloads.
/// </summary>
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

        Assert.Equal([new LocalTheme(null, collectionTheme, 7)], ThemeFiles.FindLocal(folders));

        Write("Pirates Collection/Pirates (2003)/theme.ogg", 5);
        var own = Write("Pirates Collection/Pirates (2003)/THEME.mp3", 4);
        Assert.Equal([new LocalTheme(null, own, 4)], ThemeFiles.FindLocal(folders));
    }

    [Fact]
    public void No_theme_in_any_folder_or_a_missing_folder_gives_null()
    {
        Write("Heat (1995)/Heat (1995).mkv");
        Write("Heat (1995)/theme.wav");

        Assert.Empty(ThemeFiles.FindLocal([Path.Combine(Library, "Heat (1995)"), Path.Combine(Library, "gone")]));
        Assert.Empty(ThemeFiles.FindLocal(Array.Empty<string>()));
    }

    [Theory]
    [InlineData("theme.mp3", true, null)]
    [InlineData("THEME.Ogg", true, null)]
    [InlineData("theme.de.mp3", true, "de")]
    [InlineData("Theme.JA.m4a", true, "ja")]
    [InlineData("theme.deu.mp3", false, null)]
    [InlineData("theme.xx.mp3", false, null)]
    [InlineData("theme.d.mp3", false, null)]
    [InlineData("theme.de.flac", false, null)]
    [InlineData("theme.de", false, null)]
    [InlineData("themes.de.mp3", false, null)]
    [InlineData("theme-de.mp3", false, null)]
    [InlineData("", false, null)]
    public void File_rule_reads_the_language_of_a_theme_file(string name, bool expected, string? language)
    {
        var parsed = ThemeFileRule.TryParse(name, out var found, out _);

        Assert.Equal((expected, language), (parsed, found));
    }

    [Fact]
    public void One_file_per_language_mp3_before_m4a_before_ogg_then_ordinal_name()
    {
        string[] names = ["theme.ogg", "theme.de.ogg", "theme.m4a", "theme.de.mp3", "theme.DE.mp3", "theme.ja.ogg", "notes.txt", "theme.deu.mp3"];

        var picked = ThemeFileRule.PickPerLanguage(names, n => n);

        Assert.Equal([((string?)null, "theme.m4a"), ("de", "theme.DE.mp3"), ("ja", "theme.ja.ogg")], picked);
    }

    [Fact]
    public void Local_files_of_several_languages_come_from_the_first_folder_with_any()
    {
        var movie = Path.Combine(Library, "Pirates Collection", "Pirates (2003)");
        Write("Pirates Collection/theme.fr.mp3", 9);
        var plain = Write("Pirates Collection/Pirates (2003)/theme.mp3", 3);
        var german = Write("Pirates Collection/Pirates (2003)/theme.de.ogg", 5);
        Write("Pirates Collection/Pirates (2003)/theme.deu.mp3", 6);

        Assert.Equal(
            [new LocalTheme(null, plain, 3), new LocalTheme("de", german, 5)],
            ThemeFiles.FindLocal([movie, Path.Combine(Library, "Pirates Collection")]));
    }

    [Fact]
    public void Source_downloads_get_a_hashed_name_with_the_extension_of_their_media_type()
    {
        var url = new Uri("https://themes.example.org/a/b.bin?x=1");
        var name = ThemeFiles.DownloadNameFor("org.example.full:themes", url, "audio/ogg");

        Assert.Matches("^[0-9a-f]{16}[.]ogg$", name);
        Assert.Equal(name, ThemeFiles.DownloadNameFor("org.example.full:themes", url, "AUDIO/OGG"));
        Assert.NotEqual(name, ThemeFiles.DownloadNameFor("org.example.other:themes", url, "audio/ogg"));
        Assert.Equal(".m4a", Path.GetExtension(ThemeFiles.DownloadNameFor("s", url, "audio/mp4")));
        Assert.Null(ThemeFiles.DownloadNameFor("s", url, "audio/wav"));
        Assert.Equal("121361.mp3", ThemeFiles.DownloadNameFor("121361"));
        Assert.Null(ThemeFiles.DownloadNameFor("12a"));
    }
}
