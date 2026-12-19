using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Configuration;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Streaming.Tests.Subtitles;

/// <summary>
/// <see cref="SubtitleCache"/> (Review M-6): WebVTT aus einer SRT-Datei, ein Prozess je Spur bei gleichzeitigen Abrufen,
/// neuer Schlüssel bei geänderter mtime, Aufräumen über <see cref="SubtitleCacheStep"/>. Braucht ffmpeg im PATH.
/// </summary>
public sealed class SubtitleCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "snugshelf-subtitle-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private SnugshelfSettings Settings => new() { Paths = { Cache = Path.Combine(_root, "cache") } };

    private SubtitleCache NewCache() => new(Settings, _time, NullLogger<SubtitleCache>.Instance);

    private FontAttachments NewFonts() => new(Settings, _time, FontAttachmentLimits.Default, NullLogger<FontAttachments>.Instance);

    private async Task<string> SrtAsync()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "movie.ger.srt");
        await File.WriteAllTextAsync(path, "1\n00:00:01,000 --> 00:00:02,500\nHallo Welt\n\n2\n00:00:03,000 --> 00:00:04,000\nZweite Zeile\n", Ct);
        return path;
    }

    private static void RequireFfmpeg()
    {
        if (FfmpegTools.Ffmpeg is null)
            Assert.Skip("ffmpeg not found");
    }

    [Fact]
    public async Task An_external_srt_becomes_webvtt_and_concurrent_requests_share_one_process()
    {
        RequireFfmpeg();
        var cache = NewCache();
        var source = new SubtitleSource(Guid.NewGuid(), await SrtAsync(), null);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => cache.GetAsync(source, Ct)));

        Assert.Equal(1, cache.Conversions);
        Assert.All(results, r => Assert.Equal(results[0].Path, r.Path));
        var text = await File.ReadAllTextAsync(results[0].Path!, Ct);
        Assert.StartsWith("WEBVTT", text, StringComparison.Ordinal);
        Assert.Contains("00:01.000 --> 00:02.500", text, StringComparison.Ordinal);
        Assert.Contains("Hallo Welt", text, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(cache.Root, "*.tmp"));

        // Treffer: kein neuer Prozess. Geänderte Quelle (mtime): neuer Schlüssel, neuer Prozess.
        await cache.GetAsync(source, Ct);
        Assert.Equal(1, cache.Conversions);
        File.SetLastWriteTimeUtc(source.Path, DateTime.UtcNow.AddMinutes(1));
        var changed = await cache.GetAsync(source, Ct);
        Assert.Equal(2, cache.Conversions);
        Assert.NotEqual(results[0].Path, changed.Path);
    }

    /// <summary>
    /// MicroDVD und SubViewer (D89) mit erzwungenem Demuxer: Zwei Zeilen erkennt FFmpeg allein nicht. Die Bildrate des Videos
    /// rechnet die Bilder um, eine Kopfzeile <c>{1}{1}25</c> geht vor, eine spätere Bildrate gibt einen neuen Schlüssel.
    /// </summary>
    [Fact]
    public async Task Microdvd_and_subviewer_are_converted_with_forced_demuxer_and_frame_rate()
    {
        RequireFfmpeg();
        var cache = NewCache();
        Directory.CreateDirectory(_root);
        var micro = Path.Combine(_root, "movie.de.sub");
        await File.WriteAllTextAsync(micro, "{250}{300}Hallo|Welt\n{500}{550}Zwei\n", Ct);
        var headed = Path.Combine(_root, "movie.en.sub");
        await File.WriteAllTextAsync(headed, "{1}{1}25\n{250}{300}Hello\n", Ct);
        var viewer = Path.Combine(_root, "movie.fr.sub");
        await File.WriteAllTextAsync(viewer, "[INFORMATION]\n[END INFORMATION]\n[SUBTITLE]\n00:00:10.00,00:00:12.00\nSalut\n", Ct);
        var id = Guid.NewGuid();

        var guessed = await cache.GetAsync(new SubtitleSource(id, micro, null, "microdvd"), Ct);
        var pal = await cache.GetAsync(new SubtitleSource(id, micro, null, "microdvd", 25), Ct);
        var header = await cache.GetAsync(new SubtitleSource(Guid.NewGuid(), headed, null, "microdvd", 24000d / 1001), Ct);
        var viewed = await cache.GetAsync(new SubtitleSource(Guid.NewGuid(), viewer, null, "subviewer"), Ct);

        Assert.Contains("00:10.427 --> 00:12.512", await File.ReadAllTextAsync(guessed.Path!, Ct), StringComparison.Ordinal);
        var palText = await File.ReadAllTextAsync(pal.Path!, Ct);
        Assert.Contains("00:10.000 --> 00:12.000", palText, StringComparison.Ordinal);
        Assert.Contains("Hallo\nWelt", palText, StringComparison.Ordinal);
        Assert.Contains("00:10.000 --> 00:12.000", await File.ReadAllTextAsync(header.Path!, Ct), StringComparison.Ordinal);
        Assert.Contains("00:10.000 --> 00:12.000", await File.ReadAllTextAsync(viewed.Path!, Ct), StringComparison.Ordinal);
        Assert.NotEqual(guessed.Path, pal.Path);
        Assert.Equal(4, cache.Conversions);
    }

    [Fact]
    public async Task A_missing_source_or_a_broken_file_fails_without_cache_entry()
    {
        RequireFfmpeg();
        var cache = NewCache();
        Assert.Equal("source missing", (await cache.GetAsync(new SubtitleSource(Guid.NewGuid(), Path.Combine(_root, "none.srt"), null), Ct)).Error);
        Directory.CreateDirectory(_root);
        var broken = Path.Combine(_root, "broken.mkv");
        await File.WriteAllBytesAsync(broken, new byte[1024], Ct);

        var result = await cache.GetAsync(new SubtitleSource(Guid.NewGuid(), broken, 2), Ct);

        Assert.Null(result.Path);
        Assert.NotNull(result.Error);
        Assert.Empty(Directory.Exists(cache.Root) ? Directory.GetFiles(cache.Root) : []);
    }

    [Fact]
    public async Task Housekeeping_removes_entries_without_access_for_30_days()
    {
        RequireFfmpeg();
        var cache = NewCache();
        var entry = (await cache.GetAsync(new SubtitleSource(Guid.NewGuid(), await SrtAsync(), null), Ct)).Path!;
        var stale = Path.Combine(cache.Root, "old.vtt.123.tmp");
        await File.WriteAllTextAsync(stale, "x", Ct);
        File.SetLastWriteTimeUtc(stale, _time.GetUtcNow().UtcDateTime.AddDays(-2));
        var step = new SubtitleCacheStep(cache, NewFonts());

        var first = await step.RunAsync(null!, new HousekeepingContext(_time.GetUtcNow()), Ct);
        Assert.Equal(1, first.Deleted);
        Assert.True(File.Exists(entry));

        // Ein Zugriff nach 29 Tagen frischt die Zeit auf, danach zählt die Frist neu.
        // Since D134 the key also holds the .ass of the same run; a hit renews both, so both expire together.
        var ass = Path.ChangeExtension(entry, ".ass");
        Assert.True(File.Exists(ass));
        _time.Advance(TimeSpan.FromDays(29));
        await cache.GetAsync(new SubtitleSource(Guid.Parse(Path.GetFileName(entry)[..32]), Path.Combine(_root, "movie.ger.srt"), null), Ct);
        _time.Advance(TimeSpan.FromDays(29));
        Assert.Equal(0, (await step.RunAsync(null!, new HousekeepingContext(_time.GetUtcNow()), Ct)).Deleted);
        _time.Advance(TimeSpan.FromDays(2));
        Assert.Equal(2, (await step.RunAsync(null!, new HousekeepingContext(_time.GetUtcNow()), Ct)).Deleted);
        Assert.False(File.Exists(entry));
        Assert.False(File.Exists(ass));
        Assert.Equal(1, cache.Conversions);
    }

    private async Task<string> WriteAsync(string name, byte[] bytes)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, name);
        await File.WriteAllBytesAsync(path, bytes, Ct);
        return path;
    }

    private static int Cues(string vtt) => vtt.Split("-->").Length - 1;

    private static int Dialogues(string ass) => ass.Split('\n').Count(l => l.StartsWith("Dialogue:", StringComparison.Ordinal));

    private const string StyledAss = """
        [Script Info]
        ScriptType: v4.00+
        PlayResX: 1920
        PlayResY: 1080

        [V4+ Styles]
        Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
        Style: Sign,Comic Neue,60,&H000000FF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1

        [Events]
        Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
        Dialogue: 0,0:00:00.10,0:00:00.90,Sign,,0,0,0,,{\pos(200,150)\frz15}Sign text

        """;

    [Fact]
    public async Task An_srt_with_position_and_color_keeps_both_in_the_ass_output_and_both_outputs_come_from_one_run()
    {
        RequireFfmpeg();
        var cache = NewCache();
        var srt = await WriteAsync("movie.en.srt", "1\n00:00:01,000 --> 00:00:02,000\n{\\an8}Top\n\n2\n00:00:03,000 --> 00:00:04,000\n<font color=\"#ff0000\">Red</font>\n"u8.ToArray());
        var source = new SubtitleSource(Guid.NewGuid(), srt, null, Codec: "subrip", Language: "eng");

        var ass = await cache.GetAsync(source, Ct, SubtitleOutput.Ass);
        var vtt = await cache.GetAsync(source, Ct);

        var text = await File.ReadAllTextAsync(ass.Path!, Ct);
        Assert.Contains(@"{\an8}Top", text, StringComparison.Ordinal);
        Assert.Contains(@"{\c&HFF&}Red", text, StringComparison.Ordinal);
        Assert.Equal(2, Cues(await File.ReadAllTextAsync(vtt.Path!, Ct)));
        Assert.Equal(1, cache.Conversions);
        Assert.Empty(Directory.GetFiles(cache.Root, "*.tmp*"));
    }

    [Fact]
    public async Task An_embedded_ass_track_is_copied_and_the_second_output_is_a_hit()
    {
        RequireFfmpeg();
        var cache = NewCache();
        var mkv = await TestMkv.CreateAsync(_root, StyledAss, ".ass", [], Ct);
        var source = new SubtitleSource(Guid.NewGuid(), mkv, 1, Codec: "ass");

        var vtt = await cache.GetAsync(source, Ct);
        var ass = await cache.GetAsync(source, Ct, SubtitleOutput.Ass);

        Assert.Equal(1, cache.Conversions);
        Assert.Contains("Sign text", await File.ReadAllTextAsync(vtt.Path!, Ct), StringComparison.Ordinal);
        var text = await File.ReadAllTextAsync(ass.Path!, Ct);
        Assert.Contains("PlayResX: 1920", text, StringComparison.Ordinal);
        Assert.Contains("Style: Sign,Comic Neue,60,&H000000FF", text, StringComparison.Ordinal);
        Assert.Contains(@"{\pos(200,150)\frz15}Sign text", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_external_utf8_ass_with_fonts_is_served_byte_identical()
    {
        RequireFfmpeg();
        var cache = NewCache();
        var script = StyledAss + "[Fonts]\nfontname: comic.ttf\n!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!\n[!!!!]\n\n";
        var bytes = (byte[])[0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(script.Replace("Sign text", "Grüße", StringComparison.Ordinal))];
        var path = await WriteAsync("movie.de.ass", bytes);
        var source = new SubtitleSource(Guid.NewGuid(), path, null, Codec: "ass", Language: "ger");

        var ass = await cache.GetAsync(source, Ct, SubtitleOutput.Ass);
        var vtt = await cache.GetAsync(source, Ct);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(ass.Path!, Ct));
        Assert.Contains("Grüße", await File.ReadAllTextAsync(vtt.Path!, Ct), StringComparison.Ordinal);
        Assert.Equal(1, cache.Conversions);
    }

    [Fact]
    public async Task Windows_1252_srt_and_ass_keep_their_umlauts_in_both_outputs()
    {
        RequireFfmpeg();
        var cache = NewCache();
        var cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        var srt = await WriteAsync("movie.de.srt", cp1252.GetBytes("1\r\n00:00:01,000 --> 00:00:02,000\r\nKäse\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nÄrger über Öl\r\n"));
        var ass = await WriteAsync("movie.de.ass", cp1252.GetBytes(StyledAss.Replace("Sign text", "Bär", StringComparison.Ordinal)
            + "Dialogue: 0,0:00:01.00,0:00:02.00,Sign,,0,0,0,,zweite Zeile mit ä\n"));

        foreach (var (path, codec, line) in new[] { (srt, "subrip", "Ärger über Öl"), (ass, "ass", "zweite Zeile mit ä") })
        {
            var source = new SubtitleSource(Guid.NewGuid(), path, null, Codec: codec, Language: "ger");
            var vtt = await File.ReadAllTextAsync((await cache.GetAsync(source, Ct)).Path!, Ct);
            var converted = await File.ReadAllTextAsync((await cache.GetAsync(source, Ct, SubtitleOutput.Ass)).Path!, Ct);

            Assert.Contains(line, vtt, StringComparison.Ordinal);
            Assert.Contains(line, converted, StringComparison.Ordinal);
            Assert.Equal(2, Cues(vtt));
            Assert.Equal(2, Dialogues(converted));
        }
    }

    [Fact]
    public async Task A_utf16_srt_with_bom_is_converted()
    {
        RequireFfmpeg();
        var cache = NewCache();
        var path = await WriteAsync("movie.de.srt", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("1\n00:00:01,000 --> 00:00:02,000\nÜbung macht den Meister\n")]);

        var vtt = await cache.GetAsync(new SubtitleSource(Guid.NewGuid(), path, null, Codec: "subrip"), Ct);

        var text = await File.ReadAllTextAsync(vtt.Path!, Ct);
        Assert.Contains("00:01.000 --> 00:02.000", text, StringComparison.Ordinal);
        Assert.Contains("Übung macht den Meister", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(936, "zh", "你好，世界")]
    [InlineData(936, "chi", "你好")]
    [InlineData(932, "ja", "こんにちは")]
    [InlineData(1251, "rus", "Привет")]
    public async Task A_non_utf8_srt_is_read_with_the_code_page_of_its_language(int page, string language, string line)
    {
        RequireFfmpeg();
        var cache = NewCache();
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(page)!;
        var path = await WriteAsync($"movie.{language}.srt", encoding.GetBytes($"1\n00:00:01,000 --> 00:00:02,000\n{line}\n"));
        var source = new SubtitleSource(Guid.NewGuid(), path, null, Codec: "subrip", Language: language);

        Assert.Contains(line, await File.ReadAllTextAsync((await cache.GetAsync(source, Ct)).Path!, Ct), StringComparison.Ordinal);
        Assert.Contains(line, await File.ReadAllTextAsync((await cache.GetAsync(source, Ct, SubtitleOutput.Ass)).Path!, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public void Bytes_invalid_in_the_language_code_page_are_read_as_windows_1252()
    {
        // 0xE4 is a Shift_JIS lead byte; followed by a line feed it is invalid there.
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes("Bä\nKäse\n");

        var decoded = SubtitleCharset.Decode(bytes, "jpn");

        Assert.Equal("Bä\nKäse\n", decoded.Text);
        Assert.False(decoded.IsUtf8);
        Assert.Equal(SubtitleCharset.Western, SubtitleCharset.CodePageOf("xx"));
        Assert.Equal(SubtitleCharset.Western, SubtitleCharset.CodePageOf(null));
        Assert.Equal(54936, SubtitleCharset.CodePageOf("zh-Hant"));
        Assert.Equal(1250, SubtitleCharset.CodePageOf("cze"));
    }

    [Fact]
    public async Task An_existing_vtt_without_ass_converts_only_the_ass()
    {
        RequireFfmpeg();
        var cache = NewCache();
        var source = new SubtitleSource(Guid.NewGuid(), await SrtAsync(), null, Codec: "subrip");
        var vtt = (await cache.GetAsync(source, Ct)).Path!;
        File.Delete(Path.ChangeExtension(vtt, ".ass"));
        await File.WriteAllTextAsync(vtt, "WEBVTT\n\n00:00.000 --> 00:01.000\nfrom before\n", Ct);

        var ass = await cache.GetAsync(source, Ct, SubtitleOutput.Ass);

        Assert.Equal(2, cache.Conversions);
        Assert.Contains("Hallo Welt", await File.ReadAllTextAsync(ass.Path!, Ct), StringComparison.Ordinal);
        Assert.Equal("WEBVTT\n\n00:00.000 --> 00:01.000\nfrom before\n", await File.ReadAllTextAsync(vtt, Ct));
    }

    [Fact]
    public async Task A_failing_ass_output_still_caches_the_vtt_through_the_retry()
    {
        RequireFfmpeg();
        var cache = NewCache();
        // The track is SubRip, the stale codec says ASS: copying it into the ass muxer fails, WebVTT works.
        var mkv = await TestMkv.CreateAsync(_root, "1\n00:00:00,100 --> 00:00:00,900\nHallo\n", ".srt", [], Ct);
        var source = new SubtitleSource(Guid.NewGuid(), mkv, 1, Codec: "ass");

        var ass = await cache.GetAsync(source, Ct, SubtitleOutput.Ass);
        var vtt = await cache.GetAsync(source, Ct);

        Assert.Null(ass.Path);
        Assert.Contains("ass muxer", ass.Error, StringComparison.Ordinal);
        Assert.Contains("Hallo", await File.ReadAllTextAsync(vtt.Path!, Ct), StringComparison.Ordinal);
        Assert.Equal(2, cache.Conversions);
        Assert.Equal([Path.GetFileName(vtt.Path!)], Directory.GetFiles(cache.Root).Select(Path.GetFileName));
    }
}
