using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.Subtitles;
using Snugshelf.Streaming.Transcoding;
using Snugshelf.Streaming.Tests.Subtitles;

namespace Snugshelf.IntegrationTests.Playback.Direct;

/// <summary>
/// Styled subtitles (D134) against the real host on both providers: <c>/subtitles/{id}.ass</c> keeps the script of an
/// embedded ASS track and the tags of an SRT, one ffmpeg run serves <c>.vtt</c> and <c>.ass</c>, external files keep
/// their bytes and charset, <c>/info</c> reports the typesetting flag and the font attachments of the version,
/// <c>/fonts/{hash}</c> serves them, every route checks like <c>.vtt</c>, multi-part versions merge or answer 404.
/// </summary>
public sealed class StyledSubtitleTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string StyledAss = """
        [Script Info]
        Title: Probe
        ScriptType: v4.00+
        PlayResX: 1920
        PlayResY: 1080

        [V4+ Styles]
        Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
        Style: Sign,Comic Neue,60,&H000000FF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1

        [Events]
        Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
        Dialogue: 0,0:00:01.00,0:00:02.00,Sign,,0,0,0,,{\pos(200,150)\frz15}Sign text

        """;

    private const string StyleLine = "Style: Sign,Comic Neue,60,&H000000FF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1";

    private static readonly string JapaneseAss = StyledAss.Replace("Sign text", "こんにちは", StringComparison.Ordinal);

    private static readonly byte[] Comic = TestFonts.Ttf("Comic Neue", "Comic Neue Bold", "ComicNeue-Bold");

    private static readonly byte[] SignsWoff2 = TestFonts.Woff2("signs");

    private const string PositionedSrt = "1\n00:00:01,000 --> 00:00:02,000\n{\\an8}Top\n\n2\n00:00:02,000 --> 00:00:03,000\n<font color=\"#ff0000\">Red</font>\n";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ass_keeps_the_embedded_script_and_the_srt_tags_and_one_run_writes_both_formats(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(EmbeddedAss: StyledAss, EmbeddedAssLanguage: "eng"), Ct);
        var srt = await AddExternalAsync(host, media, 1000, "subrip", "eng", "en.srt", Encoding.UTF8.GetBytes(PositionedSrt));
        await AddExternalAsync(host, media, 1001, "hdmv_pgs_subtitle", "eng", "sup", [0]);
        var cache = host.Service<SubtitleCache>();

        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);

        var token = PlaybackHarness.TokenOf(decided.StreamUrl);
        Assert.Equal([media.SubtitleId, srt], decided.Subtitles.Select(s => s.StreamId));
        Assert.All(decided.Subtitles, track =>
        {
            Assert.Equal($"api/v1/subtitles/{track.StreamId}.ass?st={Uri.EscapeDataString(token)}", track.AssUrl);
            Assert.Equal($"api/v1/subtitles/{track.StreamId}/info?st={Uri.EscapeDataString(token)}", track.InfoUrl);
            Assert.Equal($"api/v1/subtitles/{track.StreamId}.vtt?st={Uri.EscapeDataString(token)}", track.Url);
        });
        var before = cache.Conversions;
        var embedded = decided.Subtitles[0];
        using var vtt = await GetAsync(host, embedded.Url);
        using var ass = await GetAsync(host, embedded.AssUrl);

        Assert.Equal(before + 1, cache.Conversions);
        Assert.Contains("Sign text", await vtt.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, ass.StatusCode);
        Assert.Equal(("text/x-ssa", "utf-8"), (ass.Content.Headers.ContentType?.MediaType, ass.Content.Headers.ContentType?.CharSet));
        var script = await ass.Content.ReadAsStringAsync(Ct);
        Assert.Contains("PlayResX: 1920", script, StringComparison.Ordinal);
        Assert.Contains(StyleLine, script, StringComparison.Ordinal);
        Assert.Contains(@"{\pos(200,150)\frz15}Sign text", script, StringComparison.Ordinal);

        using var external = await GetAsync(host, decided.Subtitles[1].AssUrl);
        var converted = await external.Content.ReadAsStringAsync(Ct);
        Assert.Contains(@"{\an8}Top", converted, StringComparison.Ordinal);
        Assert.Contains(@"{\c&HFF&}Red", converted, StringComparison.Ordinal);
        Assert.Equal(before + 2, cache.Conversions);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_external_ass_is_byte_identical_and_a_windows_1252_srt_keeps_its_umlauts(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(), Ct);
        var assBytes = Encoding.UTF8.GetBytes(StyledAss + "\n[Fonts]\nfontname: comic.ttf\n!!!!AAAABBBB\n");
        var ass = await AddExternalAsync(host, media, 1000, "ass", "eng", "en.ass", assBytes);
        var srt = await AddExternalAsync(host, media, 1001, "subrip", "ger", "de.srt",
            CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes("1\r\n00:00:01,000 --> 00:00:02,000\r\nKäse und Öl\r\n"));
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        var token = PlaybackHarness.TokenOf(decided.StreamUrl);

        using var original = await GetAsync(host, MediaPaths.SubtitleAss(ass, token));
        using var srtVtt = await GetAsync(host, MediaPaths.Subtitle(srt, token));
        using var srtAss = await GetAsync(host, MediaPaths.SubtitleAss(srt, token));

        Assert.Equal(assBytes, await original.Content.ReadAsByteArrayAsync(Ct));
        Assert.Contains("Käse und Öl", await srtVtt.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Contains("Käse und Öl", await srtAss.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Info_reports_typesetting_and_the_font_attachments_of_the_version(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(EmbeddedAss: StyledAss, Attachments:
        [
            new(Comic, "comic.ttf", "application/x-truetype-font"),
            new(SignsWoff2, "Signs.woff2", "application/octet-stream"),
            new("notes"u8.ToArray(), "notes.txt", "text/plain"),
            new("not a font"u8.ToArray(), "broken.ttf", "application/x-truetype-font"),
        ]), Ct);
        var positioned = await AddExternalAsync(host, media, 1000, "subrip", "eng", "en.srt", Encoding.UTF8.GetBytes(PositionedSrt));
        var plain = await AddExternalAsync(host, media, 1001, "subrip", "ger", "de.srt",
            Encoding.UTF8.GetBytes("1\n00:00:01,000 --> 00:00:02,000\n<i>Kursiv</i> und <b>fett</b>\nzweite Zeile\n"));
        var japanese = await AddExternalAsync(host, media, 1002, "ass", "jpn", "ja.ass", Encoding.UTF8.GetBytes(JapaneseAss));
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        var token = PlaybackHarness.TokenOf(decided.StreamUrl);
        var comicHash = Convert.ToHexStringLower(SHA256.HashData(Comic));
        var woffHash = Convert.ToHexStringLower(SHA256.HashData(SignsWoff2));

        var embedded = await InfoAsync(host, MediaPaths.SubtitleInfo(media.SubtitleId, token));
        var tagged = await InfoAsync(host, MediaPaths.SubtitleInfo(positioned, token));
        var untagged = await InfoAsync(host, MediaPaths.SubtitleInfo(plain, token));
        var covered = await InfoAsync(host, MediaPaths.SubtitleInfo(japanese, token));

        Assert.True(embedded.Typeset);
        Assert.Equal([MediaPaths.SubtitleFont(media.SubtitleId, comicHash, token), MediaPaths.SubtitleFont(media.SubtitleId, woffHash, token)],
            embedded.Fonts.Select(f => f.Url));
        Assert.Equal(["Comic Neue", "Comic Neue Bold", "ComicNeue-Bold"], embedded.Fonts[0].Names);
        Assert.Empty(embedded.Fonts[1].Names);
        Assert.Equal([(long)Comic.Length, SignsWoff2.Length], embedded.Fonts.Select(f => f.Size));
        Assert.True(tagged.Typeset);
        Assert.Equal([MediaPaths.SubtitleFont(positioned, comicHash, token), MediaPaths.SubtitleFont(positioned, woffHash, token)],
            tagged.Fonts.Select(f => f.Url));
        Assert.False(untagged.Typeset);
        Assert.Empty(untagged.Fonts);
        Assert.True(covered.Typeset);

        using var ttf = await GetAsync(host, embedded.Fonts[0].Url);
        using var woff = await GetAsync(host, embedded.Fonts[1].Url);
        Assert.Equal(Comic, await ttf.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("font/ttf", ttf.Content.Headers.ContentType?.MediaType);
        Assert.Equal($"\"{comicHash}\"", ttf.Headers.ETag?.Tag);
        Assert.Equal(SignsWoff2, await woff.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("font/woff2", woff.Content.Headers.ContentType?.MediaType);
        using var unknown = await GetAsync(host, MediaPaths.SubtitleFont(media.SubtitleId, new string('a', 64), token));
        using var malformed = await GetAsync(host, MediaPaths.SubtitleFont(media.SubtitleId, "comic.ttf", token));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ass_info_and_font_routes_check_like_the_vtt_route(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(), Ct);
        var japanese = await AddExternalAsync(host, media, 1000, "ass", "jpn", "ja.ass", Encoding.UTF8.GetBytes(JapaneseAss));
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        var token = PlaybackHarness.TokenOf(decided.StreamUrl);
        var outsidePath = Path.Combine(host.Database.Root, "outside", "secret.ass");
        Directory.CreateDirectory(Path.GetDirectoryName(outsidePath)!);
        await File.WriteAllTextAsync(outsidePath, StyledAss, Ct);
        Guid foreign;
        Guid outside;
        Guid image;
        await using (var db = await host.DbAsync(Ct))
        {
            var folderId = (await db.MediaFiles.SingleAsync(f => f.Id == media.FileId, Ct)).LibraryFolderId;
            var version = new MediaVersion { ItemId = media.ItemId, Container = "mkv" };
            var file = new MediaFile { MediaVersionId = version.Id, Path = media.Path + ".other.mkv", MTime = DateTimeOffset.UtcNow, Size = 1, LibraryFolderId = folderId };
            var foreignStream = new MediaStream { MediaFileId = file.Id, Index = 1001, Type = MediaStreamType.Subtitle, Codec = "ass", ExternalPath = media.Path + ".fr.ass" };
            var outsideStream = new MediaStream { MediaFileId = media.FileId, Index = 1002, Type = MediaStreamType.Subtitle, Codec = "ass", ExternalPath = outsidePath };
            var imageStream = new MediaStream { MediaFileId = media.FileId, Index = 1003, Type = MediaStreamType.Subtitle, Codec = "hdmv_pgs_subtitle", ExternalPath = media.Path + ".sup" };
            db.AddRange(version, file, foreignStream, outsideStream, imageStream);
            await db.SaveChangesAsync(Ct);
            (foreign, outside, image) = (foreignStream.Id, outsideStream.Id, imageStream.Id);
        }
        var hash = new string('a', 64);

        var uncovered = await InfoAsync(host, MediaPaths.SubtitleInfo(japanese, token));
        Assert.False(uncovered.Typeset);
        Assert.Empty(uncovered.Fonts);
        foreach (var url in Routes(foreign, token))
        {
            using var denied = await GetAsync(host, url);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(PlaybackErrors.NotInSession, await AuthHost.CodeAsync(denied, Ct));
        }
        foreach (var url in Routes(outside, token).Concat(Routes(image, token)))
        {
            using var missing = await GetAsync(host, url);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        foreach (var url in Routes(japanese, "not-a-token"))
        {
            using var unauthorized = await GetAsync(host, url);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }

        IEnumerable<string> Routes(Guid stream, string st) =>
            [MediaPaths.Subtitle(stream, st), MediaPaths.SubtitleAss(stream, st), MediaPaths.SubtitleInfo(stream, st), MediaPaths.SubtitleFont(stream, hash, st)];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Multi_part_srt_merges_into_one_ass_with_the_second_part_shifted(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var spec = new TestMediaSpec(Seconds: 3, EmbeddedSubtitleLanguage: "eng");
        var (itemId, _, files) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin, [spec, spec], Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct);
        var (_, firstLength) = await KeyframeIndex.ProbeFormatAsync(files[0].Path, Ct);

        using var response = await GetAsync(host, Assert.Single(decided.Subtitles).AssUrl);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var lines = (await response.Content.ReadAsStringAsync(Ct)).Split('\n');
        Assert.Single(lines, l => l == "[Script Info]");
        var starts = lines.Where(l => l.StartsWith("Dialogue:", StringComparison.Ordinal))
            .Select(l => (Start: AssSeconds(l.Split(',')[1]), Text: l[(l.LastIndexOf(',') + 1)..])).ToList();
        Assert.Equal(["Line 1", "Line 2", "Line 3", "Line 1", "Line 2", "Line 3"], starts.Select(s => s.Text));
        Assert.Equal([0, 1, 2], starts.Take(3).Select(s => s.Start));
        Assert.Equal(firstLength + 1, starts[4].Start, 0.011);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Multi_part_ass_with_different_styles_answers_404_and_keeps_the_vtt(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var other = StyledAss.Replace("Comic Neue,60", "Comic Neue,72", StringComparison.Ordinal);
        var (itemId, _, _) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin,
            [new TestMediaSpec(Seconds: 3, EmbeddedAss: StyledAss), new TestMediaSpec(Seconds: 3, EmbeddedAss: other)], Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct);
        var track = Assert.Single(decided.Subtitles);

        using var ass = await GetAsync(host, track.AssUrl);
        using var info = await GetAsync(host, track.InfoUrl);
        using var vtt = await GetAsync(host, track.Url);

        Assert.Equal(HttpStatusCode.NotFound, ass.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, info.StatusCode);
        Assert.Equal(HttpStatusCode.OK, vtt.StatusCode);
        Assert.Equal(2, (await vtt.Content.ReadAsStringAsync(Ct)).Split("Sign text").Length - 1);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fonts_of_a_missing_part_are_skipped(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var second = TestFonts.Ttf("Part Two", "Part Two Regular", "PartTwo-Regular");
        var (itemId, _, files) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin,
        [
            new TestMediaSpec(Seconds: 3, EmbeddedAss: StyledAss, Attachments: [new(Comic, "comic.ttf", "font/ttf")]),
            new TestMediaSpec(Seconds: 3, EmbeddedAss: StyledAss, Attachments: [new(second, "two.ttf", "font/ttf")]),
        ], Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct);
        var track = Assert.Single(decided.Subtitles);
        // Parts play as remux: the stream URL carries the token as a path segment, the subtitle URL as st.
        var token = PlaybackHarness.TokenOf(track.Url);
        var secondHash = Convert.ToHexStringLower(SHA256.HashData(second));

        var both = await InfoAsync(host, track.InfoUrl);
        await using (var db = await host.DbAsync(Ct))
        {
            var part = await db.MediaFiles.SingleAsync(f => f.Id == files[1].Id, Ct);
            part.MissingSince = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(Ct);
        }
        var remaining = await InfoAsync(host, track.InfoUrl);
        using var gone = await GetAsync(host, MediaPaths.SubtitleFont(track.StreamId, secondHash, token));

        Assert.True(both.Typeset);
        Assert.Equal(["Comic Neue", "Part Two"], both.Fonts.Select(f => f.Names[0]));
        Assert.Equal(["Comic Neue"], remaining.Fonts.Select(f => f.Names[0]));
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    private static async Task<Guid> AddExternalAsync(AuthHost host, PlaybackMedia media, int index, string codec, string language, string suffix, byte[] bytes)
    {
        var path = Path.ChangeExtension(media.Path!, null) + "." + suffix;
        await File.WriteAllBytesAsync(path, bytes, Ct);
        var stream = new MediaStream
        {
            MediaFileId = media.FileId, Index = index, Type = MediaStreamType.Subtitle, Codec = codec, Language = language, ExternalPath = path,
        };
        await using var db = await host.DbAsync(Ct);
        db.Add(stream);
        await db.SaveChangesAsync(Ct);
        return stream.Id;
    }

    private static async Task<SubtitleInfo> InfoAsync(AuthHost host, string relative)
    {
        using var response = await GetAsync(host, relative);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<SubtitleInfo>(PlaybackHarness.Json, Ct))!;
    }

    private static async Task<HttpResponseMessage> GetAsync(AuthHost host, string relative)
    {
        var response = await PlaybackHarness.GetAnonymousAsync(host, relative, Ct);
        await response.Content.LoadIntoBufferAsync(Ct);
        return response;
    }

    private static double AssSeconds(string value)
    {
        var parts = value.Split(':');
        return (int.Parse(parts[0], CultureInfo.InvariantCulture) * 3600) + (int.Parse(parts[1], CultureInfo.InvariantCulture) * 60)
            + double.Parse(parts[2], CultureInfo.InvariantCulture);
    }
}
