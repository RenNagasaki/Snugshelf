using Snugshelf.Scanning.Discovery;

namespace Snugshelf.Scanning.Tests;

/// <summary>Discover, externe Untertitel und NFO-<c>dateadded</c> (ARCHITECTURE §5 Schritte 1 und 3).</summary>
public sealed class DiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "snugshelf-scan-" + Guid.NewGuid().ToString("N"));

    public DiscoveryTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string relative, string content = "x")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Walk_skips_dot_folders_and_dot_files_and_reports_size_and_mtime()
    {
        var movie = Write("Movie (2010)/Movie (2010).mkv", "12345");
        var mtime = new DateTime(2019, 3, 14, 21, 7, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(movie, mtime);
        Write(".snugshelf-trash/Old (2001)/Old (2001).mkv");
        Write("Movie (2010)/.partial.mkv");
        Write("Show/.hidden/S01E01.mkv");

        var listing = new FolderListing();
        FileDiscovery.Walk(_root, listing, TestContext.Current.CancellationToken);

        var file = Assert.Single(listing.Files);
        Assert.Equal(movie, file.Path);
        Assert.Equal(5, file.Size);
        Assert.Equal(new DateTimeOffset(mtime), file.MTime);
        Assert.Equal(["Movie (2010).mkv"], listing.NamesIn(Path.GetDirectoryName(movie)!));
    }

    [Fact]
    public void Walk_throws_for_a_missing_root()
    {
        Assert.Throws<DirectoryNotFoundException>(() =>
            FileDiscovery.Walk(Path.Combine(_root, "unmounted"), new FolderListing(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void External_subtitles_follow_the_plex_and_jellyfin_naming()
    {
        var names = new[]
        {
            "Movie (2010).mkv", "Movie (2010).de.srt", "Movie (2010).en.forced.ass", "Movie (2010).en.sdh.srt",
            "Movie (2010).srt", "Movie (2010).pt-BR.default.vtt", "Movie (2010) - 4K.mkv", "Movie (2010) - 4K.de.srt",
            "Other.de.srt", "Movie (2010).nfo",
        };
        var found = ExternalSubtitles.Find(Path.Combine(_root, "Movie (2010).mkv"), names);

        Assert.Equal(
            [
                ("Movie (2010).de.srt", "subrip", "de", (string?)null, false, false),
                ("Movie (2010).en.forced.ass", "ass", "en", null, true, false),
                ("Movie (2010).en.sdh.srt", "subrip", "en", "SDH", false, false),
                ("Movie (2010).pt-BR.default.vtt", "webvtt", "pt-br", null, false, true),
                ("Movie (2010).srt", "subrip", null, null, false, false),
            ],
            found.Select(s => (Path.GetFileName(s.Path), s.Codec, s.Language, s.Title, s.IsForced, s.IsDefault)));
    }

    [Fact]
    public void Vobsub_index_replaces_its_sub_and_gives_one_track_per_language()
    {
        Write("Movie (2010).idx", "# VobSub index file, v7 (do not modify this line!)\nsize: 720x576\npalette: ff0000, 00ff00\nlangidx: 0\n"
            + "id: de, index: 0\ntimestamp: 00:00:01:000, filepos: 000000000\nid: --, index: 1\nid: EN, index: 2\n");
        string[] names = ["Movie (2010).mkv", "Movie (2010).idx", "Movie (2010).sub", "Movie (2010).fr.sub", "Other.idx"];

        var found = ExternalSubtitles.Find(Path.Combine(_root, "Movie (2010).mkv"), names);

        Assert.Equal(
            [
                ("Movie (2010).fr.sub", "dvd_subtitle", "fr", 0),
                ("Movie (2010).idx", "dvd_subtitle", "de", 0),
                ("Movie (2010).idx", "dvd_subtitle", null, 1),
                ("Movie (2010).idx", "dvd_subtitle", "en", 2),
            ],
            found.Select(s => (Path.GetFileName(s.Path), s.Codec, s.Language, s.StreamIndex)).OrderBy(x => x.Item1, StringComparer.Ordinal).ThenBy(x => x.Item4));

        // Unlesbar oder ohne id-Zeile: eine Spur mit der Sprache aus dem Namen.
        Write("Film.de.idx", "kein VobSub");
        Assert.Equal([("de", 0)], ExternalSubtitles.Find(Path.Combine(_root, "Film.mkv"), ["Film.de.idx", "Film.de.sub"]).Select(s => (s.Language, s.StreamIndex)));
    }

    /// <summary>Eine <c>.sub</c> ohne <c>.idx</c> nach Inhalt (D89): VobSub, MicroDVD, SubViewer, sonst keine Spur.</summary>
    [Fact]
    public void Sub_without_index_is_classified_by_its_content()
    {
        File.WriteAllBytes(Path.Combine(_root, "Movie (2010).vob.sub"), [0x00, 0x00, 0x01, 0xBA, 0x44, 0x00, 0x04, 0x00]);
        Write("Movie (2010).de.sub", "{1}{1}25\n{250}{300}Hallo|Welt\n");
        Write("Movie (2010).en.sub", "\uFEFF\r\n{0}{}Start\r\n");
        Write("Movie (2010).fr.sub", "[INFORMATION]\n[TITLE]Movie\n[END INFORMATION]\n[SUBTITLE]\n00:00:10.00,00:00:12.00\nSalut\n");
        Write("Movie (2010).it.sub", "\n00:00:10.00,00:00:12.00\nCiao\n");
        Write("Movie (2010).es.sub", "Hola, esto no es un subtitulo\n{1}{2}x\n");
        Write("Movie (2010).nl.sub", "");
        string[] names = ["Movie (2010).mkv", "Movie (2010).vob.sub", "Movie (2010).de.sub", "Movie (2010).en.sub", "Movie (2010).fr.sub",
            "Movie (2010).it.sub", "Movie (2010).es.sub", "Movie (2010).nl.sub", "Movie (2010).pt.sub"];

        var found = ExternalSubtitles.Find(Path.Combine(_root, "Movie (2010).mkv"), names);

        Assert.Equal(
            [
                ("Movie (2010).de.sub", "microdvd"),
                ("Movie (2010).en.sub", "microdvd"),
                ("Movie (2010).fr.sub", "subviewer"),
                ("Movie (2010).it.sub", "subviewer"),
                // Nicht lesbar (fehlt): weiter VobSub, damit eine kurz fehlende Platte die Spur nicht ersetzt.
                ("Movie (2010).pt.sub", "dvd_subtitle"),
                ("Movie (2010).vob.sub", "dvd_subtitle"),
            ],
            found.Select(s => (Path.GetFileName(s.Path), s.Codec)));
    }

    [Fact]
    public void Nfo_date_added_is_read_without_dtd()
    {
        var nfo = Write("Movie (2010)/Movie (2010).nfo", "<?xml version=\"1.0\"?><movie><title>Movie</title><dateadded>2021-05-06 07:08:09</dateadded></movie>");
        Assert.Equal(nfo, NfoDateAdded.Locate(Path.Combine(_root, "Movie (2010)", "Movie (2010).mkv"), ["Movie (2010).mkv", "Movie (2010).nfo"]));
        Assert.Equal(new DateTimeOffset(2021, 5, 6, 7, 8, 9, TimeSpan.Zero), NfoDateAdded.Read(nfo));

        var evil = Write("evil.nfo", "<?xml version=\"1.0\"?><!DOCTYPE movie [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><movie><dateadded>&x;</dateadded></movie>");
        Assert.Null(NfoDateAdded.Read(evil));
        Assert.Null(NfoDateAdded.Read(Write("broken.nfo", "<movie><dateadded>not a date")));
        Assert.Equal(new DateTimeOffset(2020, 1, 2, 0, 0, 0, TimeSpan.Zero), NfoDateAdded.Parse("2020-01-02"));
    }

    [Fact]
    public void Movie_nfo_is_the_fallback_next_to_the_video()
    {
        Assert.Equal(Path.Combine(_root, "movie.nfo"), NfoDateAdded.Locate(Path.Combine(_root, "Movie.mkv"), ["Movie.mkv", "movie.nfo"]));
        Assert.Null(NfoDateAdded.Locate(Path.Combine(_root, "Movie.mkv"), ["Movie.mkv"]));
    }
}
