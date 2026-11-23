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

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private SubtitleCache NewCache() =>
        new(new SnugshelfSettings { Paths = { Cache = Path.Combine(_root, "cache") } }, _time, NullLogger<SubtitleCache>.Instance);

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
        var step = new SubtitleCacheStep(cache);

        var first = await step.RunAsync(null!, new HousekeepingContext(_time.GetUtcNow()), Ct);
        Assert.Equal(1, first.Deleted);
        Assert.True(File.Exists(entry));

        // Ein Zugriff nach 29 Tagen frischt die Zeit auf, danach zählt die Frist neu.
        _time.Advance(TimeSpan.FromDays(29));
        await cache.GetAsync(new SubtitleSource(Guid.Parse(Path.GetFileName(entry)[..32]), Path.Combine(_root, "movie.ger.srt"), null), Ct);
        _time.Advance(TimeSpan.FromDays(29));
        Assert.Equal(0, (await step.RunAsync(null!, new HousekeepingContext(_time.GetUtcNow()), Ct)).Deleted);
        _time.Advance(TimeSpan.FromDays(2));
        Assert.Equal(1, (await step.RunAsync(null!, new HousekeepingContext(_time.GetUtcNow()), Ct)).Deleted);
        Assert.False(File.Exists(entry));
        Assert.Equal(1, cache.Conversions);
    }
}
