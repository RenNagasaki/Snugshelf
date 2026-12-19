using Snugshelf.Core.Configuration;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.IntegrationTests.Playback.Transcode;

/// <summary>
/// <c>KeyframeIndex</c> (M3 Nachzug, D86 „Offen“): MKV aus den Cues ohne Scan der ganzen Datei, ohne Cues und bei MP4 per
/// ffprobe über alle Pakete, in jedem Fall dieselbe Liste wie der volle Scan. Ohne Datenbank, braucht ffmpeg/ffprobe.
/// </summary>
public sealed class KeyframeIndexTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"snugshelf-keyframes-{Guid.NewGuid():N}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Mkv_with_cues_reads_the_index_and_matches_the_full_scan()
    {
        var media = await TestMedia.CreateAsync(_root, new TestMediaSpec("mkv", Seconds: 60, GopSeconds: 2), Ct);
        var index = NewIndex();

        var list = await index.GetAsync(Guid.NewGuid(), media.Path, File.GetLastWriteTimeUtc(media.Path), 0, Ct);

        Assert.Equal((1, 0), (index.FromCues, index.FullScans));
        Assert.Equal(await FullScanAsync(media.Path), list.Keyframes);
        Assert.Equal(30, list.Keyframes.Count);
    }

    [Fact]
    public async Task Mkv_without_cues_and_mp4_fall_back_to_the_full_scan()
    {
        var source = await TestMedia.CreateAsync(_root, new TestMediaSpec("mkv", Seconds: 20, GopSeconds: 2), Ct);
        var live = Path.Combine(_root, "live.mkv");
        // -live 1: der Matroska-Muxer schreibt keine Cues (wie eine Aufnahme aus einem Datenstrom).
        var remux = await FfmpegTools.RunAsync(FfmpegTools.Ffmpeg!, ["-hide_banner", "-loglevel", "error", "-y", "-i", source.Path, "-c", "copy", "-live", "1", live],
            TimeSpan.FromMinutes(1), Ct);
        Assert.True(remux.ExitCode == 0, remux.Errors);
        Assert.Null(await MatroskaCues.ReadAsync(live, 0, Ct));
        var mp4 = await TestMedia.CreateAsync(_root, new TestMediaSpec("mp4", Seconds: 20, GopSeconds: 2), Ct);
        var index = NewIndex();

        var fromLive = await index.GetAsync(Guid.NewGuid(), live, File.GetLastWriteTimeUtc(live), 0, Ct);
        var fromMp4 = await index.GetAsync(Guid.NewGuid(), mp4.Path, File.GetLastWriteTimeUtc(mp4.Path), 0, Ct);

        Assert.Equal((0, 2), (index.FromCues, index.FullScans));
        Assert.Equal(await FullScanAsync(live), fromLive.Keyframes);
        Assert.Equal(10, fromMp4.Keyframes.Count);
    }

    [Fact]
    public async Task Audio_track_index_or_non_matroska_gives_no_cues()
    {
        var media = await TestMedia.CreateAsync(_root, new TestMediaSpec("mkv", Seconds: 4), Ct);
        Assert.NotNull(await MatroskaCues.ReadAsync(media.Path, 0, Ct));
        Assert.Null(await MatroskaCues.ReadAsync(media.Path, 1, Ct));
        Assert.Null(await MatroskaCues.ReadAsync(media.Path, 7, Ct));
        var text = Path.Combine(_root, "not-a-video.mkv");
        await File.WriteAllTextAsync(text, "definitely not EBML", Ct);
        Assert.Null(await MatroskaCues.ReadAsync(text, 0, Ct));
    }

    private KeyframeIndex NewIndex() => new(new SnugshelfSettings { Paths = { Cache = Path.Combine(_root, "cache") } });

    private static async Task<List<double>> FullScanAsync(string path) =>
        [.. (await KeyframeIndex.ProbeKeyframesAsync(path, 0, null, Ct)).Order()];

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
