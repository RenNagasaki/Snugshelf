using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.LiveTv.Play;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.LiveTv.Runs;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>One segment line of a live playlist: number, program date-time, length, init URI and whether a discontinuity precedes it.</summary>
public sealed record PlaylistSegment(long Sequence, DateTimeOffset ProgramDateTime, double Duration, string Init, bool Discontinuity);

/// <summary>A parsed live playlist.</summary>
public sealed record ParsedPlaylist(long MediaSequence, long DiscontinuitySequence, IReadOnlyList<PlaylistSegment> Segments, string Text);

/// <summary>
/// The real live HLS runtime on <see cref="LivePlayRig"/> (plan <c>m6-livehls</c> T3, D-10): the small test profiles
/// (<c>1080p</c> = 320x180, <c>720p</c> = 256x144, both 25 fps), one FFmpeg thread, <see cref="LiveRunOptions.ReadRate"/> 0,
/// so the schedule moves only with <see cref="MoveToAsync"/> (clock plus one sweep). The dispose ends the host and
/// asserts that every FFmpeg process the runtime started exited within 10 s (real clock) and that no more than two ever
/// ran at once. Programs of the stock channel: movie A [0, 20), clip [20, 23), movie B [23, 53), clip [53, 56),
/// movie C [56, 96) s after the epoch, all 24 fps.
/// </summary>
public sealed class LiveRunRig : IAsyncDisposable
{
    public const string Main = "1080p";

    public const string Low = "720p";

    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(10);

    private LiveRunRig(LivePlayRig play, LiveRunOptions options)
    {
        Play = play;
        Options = options;
    }

    public LivePlayRig Play { get; }

    public LiveRunOptions Options { get; }

    public AuthHost Host => Play.Host;

    public Guid ChannelId => Play.ChannelId;

    public DateTimeOffset Epoch => Play.Epoch;

    public ChannelRuns Runs => Host.Service<ChannelRuns>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<LiveRunRig> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<LiveRunOptions>? configure = null,
        Action<IServiceCollection>? services = null, params (string Key, string? Value)[] settings)
    {
        var options = new LiveRunOptions { ReadRate = 0 };
        configure?.Invoke(options);
        var play = await LivePlayRig.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton(options);
            s.AddSingleton(new TranscodeProcessOptions { Threads = 1 });
            services?.Invoke(s);
        }, [
            ("Playback:ResumeMinSeconds", "1"),
            ("LiveTv:Profiles:0:Key", Main), ("LiveTv:Profiles:0:Width", "320"), ("LiveTv:Profiles:0:Height", "180"),
            ("LiveTv:Profiles:0:Fps", "25"), ("LiveTv:Profiles:0:VideoBitrate", "600000"),
            ("LiveTv:Profiles:1:Key", Low), ("LiveTv:Profiles:1:Width", "256"), ("LiveTv:Profiles:1:Height", "144"),
            ("LiveTv:Profiles:1:Fps", "25"), ("LiveTv:Profiles:1:VideoBitrate", "300000"),
            .. settings,
        ]);
        return new LiveRunRig(play, options);
    }

    public DateTimeOffset At(double seconds) => Epoch.AddSeconds(seconds);

    /// <summary>Moves the schedule clock forward and runs one sweep (the hosted sweeper waits on the same fake clock).</summary>
    public async Task MoveToAsync(DateTimeOffset at)
    {
        await Play.AdvanceClockToAsync(at);
        await Runs.SweepAsync(Ct);
    }

    public Task SweepAsync() => Runs.SweepAsync(Ct);

    public LiveRunsSnapshot Inspect() => Runs.Inspect();

    public LiveRunSnapshot Run(string profile = Main) =>
        Assert.Single(Inspect().Runs, r => r.ChannelId == ChannelId && r.Profile == profile && r.ShiftViewerId is null);

    public async Task<LivePlay> PlayLiveAsync(AuthTokens? tokens = null, string? profile = null)
    {
        using var response = await PlayResponseAsync(tokens, profile);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var answer = (await response.Content.ReadFromJsonAsync<ChannelPlayResponse>(PlaybackHarness.Json, Ct))!;
        return answer.Live!;
    }

    public Task<HttpResponseMessage> PlayResponseAsync(AuthTokens? tokens = null, string? profile = null) =>
        Play.PlayAsync(new { mode = "liveHls", profile }, tokens);

    public Task<HttpResponseMessage> GetAsync(string relative) => Host.Client.GetAsync("/" + relative, Ct);

    public static string Sibling(string playlistUrl, string tail) => playlistUrl[..(playlistUrl.LastIndexOf('/') + 1)] + tail;

    public async Task<ParsedPlaylist> PlaylistAsync(string url)
    {
        using var response = await GetAsync(url);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text} | {Describe()}");
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return Parse(text);
    }

    /// <summary>Sweeps and reads the playlist until <paramref name="done"/> holds (bounded real-clock wait for FFmpeg output).</summary>
    public async Task<ParsedPlaylist> PlaylistUntilAsync(string url, Func<ParsedPlaylist, bool> done, double seconds = 30)
    {
        ParsedPlaylist? last = null;
        await WaitForAsync(async () =>
        {
            await SweepAsync();
            last = await PlaylistAsync(url);
            return last.Segments.Count > 0 && done(last);
        }, () => $"the playlist ({last?.Text}) | {Describe()}", seconds);
        return last!;
    }

    public async Task<byte[]> BytesAsync(string url)
    {
        using var response = await GetAsync(url);
        if (response.StatusCode != HttpStatusCode.OK)
            Assert.Fail($"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)} | {Describe()}");
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    /// <summary>Init plus the listed segments of <paramref name="playlistUrl"/> as one fMP4 file for ffprobe.</summary>
    public async Task<string> ProbeFileAsync(string playlistUrl, IEnumerable<PlaylistSegment> segments)
    {
        var list = segments.ToList();
        var parts = new List<byte[]> { await BytesAsync(Sibling(playlistUrl, list[0].Init)) };
        foreach (var segment in list)
            parts.Add(await BytesAsync(Sibling(playlistUrl, $"seg/{segment.Sequence.ToString(CultureInfo.InvariantCulture)}.m4s")));
        return await HlsProbe.WriteAsync(Path.Combine(Host.Database.Root, "probe"), parts, Ct);
    }

    public static ParsedPlaylist Parse(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        long Value(string tag) => lines.FirstOrDefault(l => l.StartsWith(tag, StringComparison.Ordinal)) is { } line
            ? long.Parse(line[tag.Length..], CultureInfo.InvariantCulture) : 0;
        var segments = new List<PlaylistSegment>();
        var sequence = Value("#EXT-X-MEDIA-SEQUENCE:");
        string init = "";
        var discontinuity = false;
        DateTimeOffset pdt = default;
        double duration = 0;
        foreach (var line in lines)
        {
            if (line == "#EXT-X-DISCONTINUITY")
                discontinuity = true;
            else if (line.StartsWith("#EXT-X-MAP:URI=\"", StringComparison.Ordinal))
                init = line["#EXT-X-MAP:URI=\"".Length..^1];
            else if (line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:", StringComparison.Ordinal))
                pdt = DateTimeOffset.Parse(line["#EXT-X-PROGRAM-DATE-TIME:".Length..], CultureInfo.InvariantCulture);
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                duration = double.Parse(line["#EXTINF:".Length..].TrimEnd(','), CultureInfo.InvariantCulture);
            else if (line.StartsWith("seg/", StringComparison.Ordinal))
            {
                var n = long.Parse(line["seg/".Length..^".m4s".Length], CultureInfo.InvariantCulture);
                Assert.Equal(sequence + segments.Count, n);
                segments.Add(new PlaylistSegment(n, pdt, duration, init, discontinuity));
                discontinuity = false;
            }
        }
        return new ParsedPlaylist(sequence, Value("#EXT-X-DISCONTINUITY-SEQUENCE:"), segments, text);
    }

    /// <summary>Generates a file into the movie library and adds item, version, file and streams for it.</summary>
    public async Task<PlaybackMedia> AddMediaAsync(string title, LiveMediaSpec spec) => (await AddPartsAsync(title, spec, 1)).Media;

    /// <summary>
    /// Generates <paramref name="parts"/> files of <paramref name="spec"/> into one version of a new movie (with more than
    /// one: <c>PartNumber</c> 1 to n). <see cref="PlaybackMedia.FileId"/> is part 1; the files come back in part order.
    /// </summary>
    public async Task<(PlaybackMedia Media, IReadOnlyList<MediaFile> Files)> AddPartsAsync(string title, LiveMediaSpec spec, int parts)
    {
        var folder = Path.Combine(Host.Database.Root, "media", "live");
        var created = Epoch.AddDays(-1);
        var item = new Item
        {
            LibraryId = Play.MovieLibraryId, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = created, CreatedAt = created, UpdatedAt = created,
        };
        var version = new MediaVersion
        {
            ItemId = item.Id, Container = spec.Container, Width = spec.Width, Height = spec.Height, VideoRange = "SDR",
            Runtime = TimeSpan.FromSeconds(spec.Seconds * parts),
        };
        var files = new List<MediaFile>();
        var streams = new List<MediaStream>();
        for (var part = 1; part <= parts; part++)
        {
            var generated = await LiveMedia.CreateAsync(folder, spec, Ct);
            var info = new FileInfo(generated.Path);
            var file = new MediaFile
            {
                MediaVersionId = version.Id, Path = generated.Path, MTime = info.LastWriteTimeUtc, Size = info.Length, PartNumber = parts > 1 ? part : null,
            };
            foreach (var stream in generated.Streams)
                stream.MediaFileId = file.Id;
            files.Add(file);
            streams.AddRange(generated.Streams);
        }
        await using var db = await Host.DbAsync(Ct);
        db.AddRange(item, version);
        db.AddRange(files);
        db.AddRange(streams);
        await db.SaveChangesAsync(Ct);
        return (new PlaybackMedia(item.Id, version.Id, files[0].Id, Guid.Empty, Guid.Empty, Guid.Empty, files[0].Path), files);
    }

    /// <summary>
    /// Pins the embedded audio stream <paramref name="streamIndex"/> of part 1 of <paramref name="media"/> on the channel with
    /// the values the pin API copies from it.
    /// </summary>
    public async Task PinAudioAsync(PlaybackMedia media, int streamIndex)
    {
        await using var db = await Host.DbAsync(Ct);
        var stream = await db.MediaStreams.AsNoTracking()
            .SingleAsync(s => s.MediaFileId == media.FileId && s.Index == streamIndex && s.Type == MediaStreamType.Audio, Ct);
        var pin = AudioPinRef.Of(AudioCandidate.From(stream));
        db.ChannelAudioPins.Add(new ChannelAudioPin
        {
            ChannelId = ChannelId, ItemId = media.ItemId, StreamIndex = pin.StreamIndex, Language = pin.Language, Title = pin.Title,
            Channels = pin.Channels, CreatedAt = Epoch, UpdatedAt = Epoch,
        });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// Replaces every program of the channel by <paramref name="programs"/> back to back from <paramref name="start"/>
    /// (default: the epoch): item (null = no item), length, in-point in seconds and role.
    /// </summary>
    public async Task<IReadOnlyList<ChannelProgram>> ReplaceProgramsAsync(IEnumerable<(PlaybackMedia? Media, double Seconds, double InPoint, ProgramRole Role)> programs,
        DateTimeOffset? start = null)
    {
        await using var db = await Host.DbAsync(Ct);
        await db.ChannelPrograms.Where(p => p.ChannelId == ChannelId).ExecuteDeleteAsync(Ct);
        var at = start ?? Epoch;
        var rows = new List<ChannelProgram>();
        var group = 1L;
        foreach (var (media, seconds, inPoint, role) in programs)
        {
            var end = at + TimeSpan.FromSeconds(seconds);
            rows.Add(new ChannelProgram
            {
                ChannelId = ChannelId, StartsAt = at, EndsAt = end, ItemId = media?.ItemId, MediaVersionId = media?.VersionId,
                InPointTicks = TimeSpan.FromSeconds(inPoint).Ticks, OutPointTicks = TimeSpan.FromSeconds(inPoint + seconds).Ticks, Role = role,
                GroupId = group++, Title = media is null ? "Slate" : "Program",
            });
            at = end;
        }
        db.ChannelPrograms.AddRange(rows);
        await db.SaveChangesAsync(Ct);
        return rows;
    }

    public async Task EditChannelAsync(Action<Channel> edit)
    {
        await using var db = await Host.DbAsync(Ct);
        var channel = await db.Channels.SingleAsync(c => c.Id == ChannelId, Ct);
        edit(channel);
        await db.SaveChangesAsync(Ct);
    }

    public string Describe() => string.Join("; ", Inspect().Runs.Select(r =>
        $"{r.Key} {r.State} viewers={r.CountingViewers.Count} pids=[{string.Join(',', r.LiveProcessIds)}] programs=[{string.Join(',', r.ProgramsStarted)}] ready=[{string.Join(',', r.ReadyCells)}]"));

    /// <summary>Waits on the real clock (bounded) until <paramref name="condition"/> holds, for FFmpeg output only.</summary>
    public static Task WaitForAsync(Func<Task<bool>> condition, string what, double seconds = 20) => WaitForAsync(condition, () => what, seconds);

    public static async Task WaitForAsync(Func<Task<bool>> condition, Func<string> what, double seconds = 20)
    {
        var started = Stopwatch.GetTimestamp();
        while (!await condition())
        {
            if (Stopwatch.GetElapsedTime(started).TotalSeconds > seconds)
                Assert.Fail($"timed out after {seconds} s waiting for {what()}");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>Every process id exited within 10 s on the real clock.</summary>
    public static async Task AssertExitedAsync(IReadOnlyList<int> pids)
    {
        var started = Stopwatch.GetTimestamp();
        while (pids.Any(Alive) && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10))
            await Task.Delay(50, Ct);
        Assert.DoesNotContain(pids, Alive);
    }

    public async ValueTask DisposeAsync()
    {
        var snapshot = Runs.Inspect();
        await Play.DisposeAsync();
        var started = Stopwatch.GetTimestamp();
        var alive = snapshot.StartedProcessIds.Where(Alive).ToList();
        while (alive.Count > 0 && Stopwatch.GetElapsedTime(started) < ExitWait)
        {
            await Task.Delay(50, CancellationToken.None);
            alive = alive.Where(Alive).ToList();
        }
        Assert.True(alive.Count == 0, $"FFmpeg processes still running: {string.Join(',', alive)}");
        Assert.True(snapshot.PeakProcesses <= 2, $"{snapshot.PeakProcesses} FFmpeg processes ran at once");
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
