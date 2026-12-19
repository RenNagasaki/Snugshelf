using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Configuration;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Streaming.Tests.Subtitles;

/// <summary>
/// <see cref="FontAttachments"/> and the font part of <see cref="SubtitleCacheStep"/> (D134) on MKVs built by ffmpeg.
/// Needs ffmpeg and ffprobe in the PATH.
/// </summary>
public sealed class FontAttachmentsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "snugshelf-font-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Comic = TestFonts.Ttf("Comic Neue", "Comic Neue Bold", "ComicNeue-Bold");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private SnugshelfSettings Settings => new() { Paths = { Cache = Path.Combine(_root, "cache") } };

    private string Media => Path.Combine(_root, "media");

    private FontAttachments NewFonts(FontAttachmentLimits? limits = null) =>
        new(Settings, _time, limits ?? FontAttachmentLimits.Default, NullLogger<FontAttachments>.Instance);

    private string Blob(FontAttachments fonts, FontAttachment font) => Path.Combine(fonts.Root, FontAttachments.BlobsFolder, font.BlobName);

    private static string Index(FontAttachments fonts) => Directory.GetFiles(Path.Combine(fonts.Root, FontAttachments.IndexFolder)).Single();

    [Fact]
    public async Task Only_valid_fonts_are_stored_in_attachment_order_and_a_second_call_starts_no_process()
    {
        var woff2 = TestFonts.Woff2("woff2-body");
        var mkv = await TestMkv.CreateAsync(Media, null, ".ass",
        [
            new(Comic, "comic.ttf", "application/x-truetype-font"),
            new(woff2, "Signs.WOFF2", "application/octet-stream"),
            new("just text"u8.ToArray(), "readme.txt", "text/plain"),
            new("not a font at all"u8.ToArray(), "broken.ttf", "application/x-truetype-font"),
        ], Ct);
        var fonts = NewFonts();

        var found = await fonts.GetAsync(Guid.NewGuid(), mkv, Ct);

        Assert.Equal(2, fonts.Processes);
        Assert.Equal(2, found.Count);
        Assert.Equal((".ttf", (long)Comic.Length), (found[0].Extension, found[0].Size));
        Assert.Equal(["Comic Neue", "Comic Neue Bold", "ComicNeue-Bold"], found[0].Names);
        Assert.Equal((".woff2", (long)woff2.Length), (found[1].Extension, found[1].Size));
        Assert.Empty(found[1].Names);
        Assert.Equal(Comic, await File.ReadAllBytesAsync(Blob(fonts, found[0]), Ct));
        Assert.Equal(woff2, await File.ReadAllBytesAsync(Blob(fonts, found[1]), Ct));
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Comic)), found[0].Hash);
        Assert.Empty(Directory.GetDirectories(Path.Combine(fonts.Root, FontAttachments.TempFolder)));

        var again = await fonts.GetAsync(Guid.Parse(Path.GetFileName(Index(fonts))[..32]), mkv, Ct);

        Assert.Equal(2, fonts.Processes);
        Assert.Equal(found, again, (a, b) => a.Hash == b.Hash && a.Extension == b.Extension && a.Names.SequenceEqual(b.Names));
    }

    [Fact]
    public async Task The_filename_tag_never_becomes_a_path_and_the_extension_comes_from_whitelist_or_mimetype()
    {
        var otf = TestFonts.Ttf("Other", "Other Regular", "Other-Regular");
        var mkv = await TestMkv.CreateAsync(Media, null, ".ass",
        [
            new(Comic, "../../evil.ttf", "application/x-truetype-font"),
            new(otf, "x.exe", "font/otf"),
        ], Ct);
        var fonts = NewFonts();

        var found = await fonts.GetAsync(Guid.NewGuid(), mkv, Ct);

        Assert.Equal([".ttf", ".otf"], found.Select(f => f.Extension));
        Assert.Equal(
            new[] { found[0].Hash + ".ttf", found[1].Hash + ".otf" }.Order(StringComparer.Ordinal),
            Directory.GetFiles(Path.Combine(fonts.Root, FontAttachments.BlobsFolder)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Empty(Directory.GetFiles(_root, "evil*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_root)!, "evil.ttf"));
    }

    [Fact]
    public async Task The_cap_limits_the_fonts_per_file()
    {
        var mkv = await TestMkv.CreateAsync(Media, null, ".ass",
        [
            new(TestFonts.Ttf("A", "A", "A"), "a.ttf", "font/ttf"),
            new(TestFonts.Ttf("B", "B", "B"), "b.ttf", "font/ttf"),
            new(TestFonts.Ttf("C", "C", "C"), "c.ttf", "font/ttf"),
        ], Ct);

        var found = await NewFonts(new FontAttachmentLimits(MaxFonts: 2)).GetAsync(Guid.NewGuid(), mkv, Ct);
        var bySize = await NewFonts(new FontAttachmentLimits(MaxBytes: Comic.Length)).GetAsync(Guid.NewGuid(), mkv, Ct);

        Assert.Equal(["A", "B"], found.Select(f => f.Names[0]));
        Assert.Equal(["A"], bySize.Select(f => f.Names[0]));
    }

    [Fact]
    public async Task Two_files_with_the_same_font_share_one_blob_with_a_fresh_mtime()
    {
        var first = await TestMkv.CreateAsync(Media, null, ".ass", [new(Comic, "comic.ttf", "font/ttf")], Ct);
        var second = await TestMkv.CreateAsync(Media, null, ".ass", [new(Comic, "ComicNeue.ttf", "application/x-font-ttf")], Ct);
        var fonts = NewFonts();
        var font = Assert.Single(await fonts.GetAsync(Guid.NewGuid(), first, Ct));
        File.SetLastWriteTimeUtc(Blob(fonts, font), _time.GetUtcNow().UtcDateTime.AddDays(-20));
        _time.Advance(TimeSpan.FromHours(5));

        var shared = Assert.Single(await fonts.GetAsync(Guid.NewGuid(), second, Ct));

        Assert.Equal(font.Hash, shared.Hash);
        Assert.Single(Directory.GetFiles(Path.Combine(fonts.Root, FontAttachments.BlobsFolder)));
        Assert.Equal(_time.GetUtcNow().UtcDateTime, File.GetLastWriteTimeUtc(Blob(fonts, font)), TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(fonts.Root, FontAttachments.IndexFolder)).Length);
    }

    [Fact]
    public async Task Files_other_than_matroska_or_webm_are_not_probed()
    {
        Directory.CreateDirectory(Media);
        var mp4 = Path.Combine(Media, "movie.mp4");
        await File.WriteAllBytesAsync(mp4, new byte[64], Ct);
        var fonts = NewFonts();

        Assert.Empty(await fonts.GetAsync(Guid.NewGuid(), mp4, Ct));
        Assert.Empty(await fonts.GetAsync(Guid.NewGuid(), Path.Combine(Media, "missing.mkv"), Ct));
        Assert.Equal(0, fonts.Processes);
    }

    [Fact]
    public async Task An_index_entry_whose_blob_is_gone_is_not_found_and_the_index_is_removed()
    {
        var mkv = await TestMkv.CreateAsync(Media, null, ".ass", [new(Comic, "comic.ttf", "font/ttf")], Ct);
        var fonts = NewFonts();
        var id = Guid.NewGuid();
        var font = Assert.Single(await fonts.GetAsync(id, mkv, Ct));

        var blob = await fonts.FindAsync(id, mkv, font.Hash, Ct);
        Assert.Equal(Blob(fonts, font), blob?.Path);
        Assert.Null(await fonts.FindAsync(id, mkv, new string('0', 64), Ct));
        File.Delete(Blob(fonts, font));

        Assert.Null(await fonts.FindAsync(id, mkv, font.Hash, Ct));
        Assert.Empty(Directory.GetFiles(Path.Combine(fonts.Root, FontAttachments.IndexFolder)));
        Assert.Equal(2, fonts.Processes);

        // The next request rebuilds the index and the blob.
        Assert.Equal(font.Hash, Assert.Single(await fonts.GetAsync(id, mkv, Ct)).Hash);
        Assert.True(File.Exists(Blob(fonts, font)));
    }

    [Fact]
    public async Task Cleanup_deletes_old_ass_indexes_unreferenced_blobs_and_temp_folders_and_keeps_the_rest()
    {
        var cache = new SubtitleCache(Settings, _time, NullLogger<SubtitleCache>.Instance);
        var fonts = NewFonts();
        var oldFile = await TestMkv.CreateAsync(Media, null, ".ass", [new(TestFonts.Ttf("Old", "Old", "Old"), "old.ttf", "font/ttf")], Ct);
        var keptFile = await TestMkv.CreateAsync(Media, null, ".ass", [new(Comic, "comic.ttf", "font/ttf")], Ct);
        var old = Assert.Single(await fonts.GetAsync(Guid.NewGuid(), oldFile, Ct));
        var kept = Assert.Single(await fonts.GetAsync(Guid.NewGuid(), keptFile, Ct));
        var oldIndex = Directory.GetFiles(Path.Combine(fonts.Root, FontAttachments.IndexFolder))
            .Single(i => File.ReadAllText(i).Contains(old.Hash, StringComparison.Ordinal));
        Directory.CreateDirectory(cache.Root);
        var staleAss = Path.Combine(cache.Root, "stale.ass");
        var freshAss = Path.Combine(cache.Root, "fresh.ass");
        await File.WriteAllTextAsync(staleAss, "[Script Info]", Ct);
        await File.WriteAllTextAsync(freshAss, "[Script Info]", Ct);
        var staleTemp = Directory.CreateDirectory(Path.Combine(fonts.Root, FontAttachments.TempFolder, "stale")).FullName;
        var freshTemp = Directory.CreateDirectory(Path.Combine(fonts.Root, FontAttachments.TempFolder, "fresh")).FullName;
        var now = _time.GetUtcNow().UtcDateTime;
        foreach (var path in new[] { staleAss, oldIndex, Blob(fonts, old), Blob(fonts, kept) })
            File.SetLastWriteTimeUtc(path, now.AddDays(-31));
        File.SetLastWriteTimeUtc(freshAss, now.AddDays(-1));
        Directory.SetLastWriteTimeUtc(staleTemp, now.AddDays(-2));
        Directory.SetLastWriteTimeUtc(freshTemp, now.AddHours(-12));

        var result = await new SubtitleCacheStep(cache, fonts).RunAsync(null!, new HousekeepingContext(_time.GetUtcNow()), Ct);

        Assert.Equal(4, result.Deleted);
        Assert.False(File.Exists(staleAss));
        Assert.False(File.Exists(oldIndex));
        Assert.False(File.Exists(Blob(fonts, old)));
        Assert.False(Directory.Exists(staleTemp));
        Assert.True(File.Exists(freshAss));
        Assert.True(File.Exists(Blob(fonts, kept)));
        Assert.True(Directory.Exists(freshTemp));
        Assert.Single(Directory.GetFiles(Path.Combine(fonts.Root, FontAttachments.IndexFolder)));
    }

    [Fact]
    public async Task Cleanup_keeps_an_old_blob_that_an_index_written_after_the_listing_refers_to()
    {
        var fonts = NewFonts();
        var first = await TestMkv.CreateAsync(Media, null, ".ass", [new(Comic, "comic.ttf", "font/ttf")], Ct);
        var second = await TestMkv.CreateAsync(Media, null, ".ass", [new(Comic, "comic.ttf", "font/ttf")], Ct);
        var font = Assert.Single(await fonts.GetAsync(Guid.NewGuid(), first, Ct));
        var now = _time.GetUtcNow().UtcDateTime;
        File.SetLastWriteTimeUtc(Index(fonts), now.AddDays(-31));
        File.SetLastWriteTimeUtc(Blob(fonts, font), now.AddDays(-31));
        var racing = new IndexWrittenAfterListing(fonts, () => fonts.GetAsync(Guid.NewGuid(), second, Ct));
        var cache = new SubtitleCache(Settings, _time, NullLogger<SubtitleCache>.Instance);

        var result = await new SubtitleCacheStep(cache, racing).RunAsync(null!, new HousekeepingContext(_time.GetUtcNow()), Ct);

        Assert.Equal(1, result.Deleted);
        Assert.Empty(racing.Listed);
        Assert.True(File.Exists(Blob(fonts, font)));
        Assert.Equal(font.Hash, Assert.Single(fonts.ReferencedBlobs())[..64]);
    }

    /// <summary>Writes a new index (a parallel <c>/info</c>) right after the cleanup listed the referenced blobs.</summary>
    private sealed class IndexWrittenAfterListing(FontAttachments inner, Func<Task> write) : IFontAttachments
    {
        public IReadOnlySet<string> Listed { get; private set; } = new HashSet<string>();

        public string Root => inner.Root;

        public Task<IReadOnlyList<FontAttachment>> GetAsync(Guid mediaFileId, string path, CancellationToken cancellationToken) =>
            inner.GetAsync(mediaFileId, path, cancellationToken);

        public Task<FontBlob?> FindAsync(Guid mediaFileId, string path, string hash, CancellationToken cancellationToken) =>
            inner.FindAsync(mediaFileId, path, hash, cancellationToken);

        public IReadOnlySet<string> ReferencedBlobs()
        {
            Listed = inner.ReferencedBlobs();
            write().GetAwaiter().GetResult();
            return Listed;
        }
    }
}
