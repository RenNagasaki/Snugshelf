using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.IntegrationTests.Playback.Transcode;

/// <summary>
/// Plan <c>m3-transcode</c>: Remux und Transcode nach HLS-fMP4 mit echtem FFmpeg (Software, <c>-threads 2</c>). Alle
/// FFmpeg-Klassen teilen <see cref="TranscodeCollection"/>, damit höchstens zwei FFmpeg-Prozesse gleichzeitig laufen.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class TranscodeTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<DatabaseKind, int> KindsAndGops => new()
    {
        { DatabaseKind.Postgres, 2 },
        { DatabaseKind.Sqlite, 2 },
        { DatabaseKind.Postgres, 10 },
        { DatabaseKind.Sqlite, 10 },
    };

    private Task<(AuthHost Host, AuthTokens Admin)> StartAsync(DatabaseKind kind, Action<IServiceCollection> mode, params (string Key, string? Value)[] settings) =>
        StartAsync(kind, mode, HlsCommand.DefaultReadRate, settings);

    private async Task<(AuthHost Host, AuthTokens Admin)> StartAsync(DatabaseKind kind, Action<IServiceCollection> mode, double readRate,
        params (string Key, string? Value)[] settings) =>
        await PlaybackHarness.StartAsync(kind, postgres, Ct, services =>
        {
            mode(services);
            services.AddSingleton(new TranscodeProcessOptions { Threads = 2, ReadRate = readRate });
        }, settings);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parts_remux_as_one_gapless_stream_with_merged_subtitles(DatabaseKind kind)
    {
        // Echte Entscheidung: zwei MKV-Teile spielten einzeln direkt, zusammen nur verkettet (D88).
        var (host, admin) = await StartAsync(kind, _ => { }, TranscodeCollection.ContentReadRate, ("Transcode:SegmentsAhead", "2"));
        await using var _ = host;
        var spec = new TestMediaSpec(Seconds: 20, GopSeconds: 2, ExternalSubtitleLanguage: "eng");
        var (itemId, _, files) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin, [spec, spec], Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct);
        Assert.Equal(PlaybackMode.Remux, decided.Mode);
        Assert.Contains(PlaybackReasons.MultiPart, decided.Reasons);
        Assert.All(decided.AudioTracks, t => Assert.Contains(files[0].Streams, s => s.Id == t.StreamId));

        var hls = new HlsClient(host, decided);
        var durations = await hls.SegmentsAsync(Ct);
        Assert.Equal(40, durations.Sum(), 0.1);
        var init = await hls.BytesAsync("init.mp4", Ct);
        // Seek in Teil 2 zuerst, dann der Rest: ein Strom ohne Lücke über die Grenze der Teile.
        var segments = new byte[durations.Count][];
        segments[^1] = await hls.BytesAsync($"{durations.Count - 1}.m4s", Ct);
        for (var i = 0; i < durations.Count - 1; i++)
            segments[i] = await hls.BytesAsync($"{i}.m4s", Ct);
        var probe = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), [init, .. segments], Ct);
        Assert.Equal("h264,video;aac,audio", await HlsProbe.StreamsAsync(probe, Ct));
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 40);

        // Externe SRT je Teil → eine WebVTT-Datei, Teil 2 um die Länge von Teil 1 verschoben.
        var subtitle = Assert.Single(decided.Subtitles);
        using var response = await host.Client.GetAsync("/" + subtitle.Url, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var vtt = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(2, vtt.Split("Line 1\n", StringSplitOptions.None).Length - 1);
        // Versatz = Länge von Teil 1 laut ffprobe (etwa 20,02 s, Audio etwas länger), dieselbe wie in der Concat-Liste.
        Assert.Matches(@"00:00:20\.0\d\d --> 00:00:20\.9\d\d\nLine 1\n", vtt);
        Assert.Matches(@"00:00:39\.0\d\d --> 00:00:39\.9\d\d\nLine 20\n", vtt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parts_transcode_over_the_boundary_and_a_missing_part_stops_playback(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind, TestDoubles.UseMode(PlaybackMode.Transcode));
        await using var _ = host;
        var spec = new TestMediaSpec(Seconds: 9, GopSeconds: 2);
        var (itemId, _, files) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin, [spec, spec], Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct);
        var hls = new HlsClient(host, decided);
        var durations = await hls.SegmentsAsync(Ct);
        // Je Teil etwa 9,02 s (Audio etwas länger als das Video), feste 6-s-Segmente über die Summe.
        Assert.Equal(18, durations.Sum(), 0.2);
        Assert.Equal((int)Math.Ceiling(durations.Sum() / 6), durations.Count);
        var init = await hls.BytesAsync("init.mp4", Ct);
        // Segment 1 (6 bis 12 s) liegt über der Grenze bei 9 s.
        var middle = await hls.BytesAsync("1.m4s", Ct);
        var packets = await HlsProbe.PacketsAsync(await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), [init, middle], Ct), Ct);
        var video = packets.Where(p => p.Stream == 0).ToList();
        Assert.Equal(6 + HlsCommand.TimestampOffset, video.Min(p => p.Pts), 0.05);
        Assert.Equal(12 + HlsCommand.TimestampOffset, video.Max(p => p.Pts + p.Duration), 0.1);

        await using (var db = await host.DbAsync(Ct))
        {
            var second = await db.MediaFiles.SingleAsync(f => f.Id == files[1].Id, Ct);
            second.MissingSince = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(Ct);
        }
        using var refused = await PlaybackHarness.SendDecideAsync(host, admin, new { itemId, deviceProfile = Profiles.Mkv }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains(PlaybackErrors.PartsUnavailable, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parts_with_another_frame_size_transcode_to_the_size_of_part_one(DatabaseKind kind)
    {
        // Echte Entscheidung: gleiche Spuren, Teil 2 kleiner → Copy bräche, also Transcode auf 320x180 (D88 Nachzug).
        var (host, admin) = await StartAsync(kind, _ => { });
        await using var _ = host;
        var (itemId, _, _) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin,
            [new TestMediaSpec(Seconds: 8, GopSeconds: 2), new TestMediaSpec(Seconds: 8, Width: 256, Height: 144, GopSeconds: 2)], Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct);
        Assert.Equal(PlaybackMode.Transcode, decided.Mode);
        Assert.Contains(PlaybackReasons.PartsDiffer, decided.Reasons);

        var hls = new HlsClient(host, decided);
        var durations = await hls.SegmentsAsync(Ct);
        var segments = new List<byte[]> { await hls.BytesAsync("init.mp4", Ct) };
        for (var i = 0; i < durations.Count; i++)
            segments.Add(await hls.BytesAsync($"{i}.m4s", Ct));
        var probe = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), segments, Ct);
        Assert.Equal(["320x180"], await HlsProbe.FrameSizesAsync(probe, Ct));
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 16);
    }

    /// <summary>Kann AC3 direkt: Copy wäre ohne Abweichung möglich, also prüft der Test wirklich den Vergleich der Teile.</summary>
    private static readonly object Ac3Browser = new
    {
        containers = new[] { "mp4", "hls-fmp4" },
        video = new[] { new { codec = "h264" } },
        audio = new[] { new { codec = "ac3" }, new { codec = "aac" } },
        subtitles = new { text = new[] { "webvtt" }, image = false },
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parts_with_other_audio_channels_and_sample_rate_encode_only_the_audio(DatabaseKind kind)
    {
        // AC3 2.0 mit 48 kHz und 5.1 mit 44,1 kHz (D88 Nachzug 2): Video bleibt Copy, Audio neu mit Kanälen und Rate von Teil 1.
        var (host, admin) = await StartAsync(kind, _ => { });
        await using var _ = host;
        var (itemId, _, _) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin,
        [
            new TestMediaSpec(Container: "mp4", Seconds: 8, GopSeconds: 2, AudioCodec: "ac3"),
            new TestMediaSpec(Container: "mp4", Seconds: 8, GopSeconds: 2, AudioCodec: "ac3", AudioChannels: 6, SampleRate: 44_100),
        ], Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, itemId, Ct, profile: Ac3Browser);
        Assert.Equal(PlaybackMode.Remux, decided.Mode);
        Assert.Contains(PlaybackReasons.PartsDiffer, decided.Reasons);

        var hls = new HlsClient(host, decided);
        var durations = await hls.SegmentsAsync(Ct);
        var segments = new List<byte[]> { await hls.BytesAsync("init.mp4", Ct) };
        for (var i = 0; i < durations.Count; i++)
            segments.Add(await hls.BytesAsync($"{i}.m4s", Ct));
        var probe = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), segments, Ct);
        Assert.Equal("aac,2,48000", await HlsProbe.AudioAsync(probe, Ct));
        Assert.Equal(16, await HlsProbe.DecodedAudioSecondsAsync(probe, Ct), 0.2);
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 16);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parts_with_aac_of_other_channels_are_not_playable(DatabaseKind kind)
    {
        // AAC hängt an der Extradata von Teil 1, Teil 2 dekodiert hinter dem Concat-Demuxer nicht (gemessen, D88 Nachzug 2).
        var (host, admin) = await StartAsync(kind, _ => { });
        await using var _ = host;
        var (itemId, _, _) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin,
            [new TestMediaSpec(Seconds: 2), new TestMediaSpec(Seconds: 2, AudioChannels: 6)], Ct);
        using var refused = await PlaybackHarness.SendDecideAsync(host, admin, new { itemId, deviceProfile = Profiles.Browser }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains(PlaybackErrors.PartsIncompatible, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    public static TheoryData<DatabaseKind, bool> KindsAndVobSubIndex => new()
    {
        { DatabaseKind.Postgres, false },
        { DatabaseKind.Sqlite, true },
    };

    [Theory]
    [MemberData(nameof(KindsAndVobSubIndex))]
    public async Task Parts_burn_the_external_image_subtitles_of_every_part(DatabaseKind kind, bool index)
    {
        // VobSub je Teil ab 1 s alle 4 s für 2 s: Teil 1 bei 1 und 5 s, Teil 2 (ab 10 s) bei 11 und 15 s (D88 Nachzug).
        // Mit .idx (D88 Nachzug 2): Liste ohne inpoint, Farbe aus der Palette (grau), ohne rät der Decoder weiß.
        var (host, admin) = await StartAsync(kind, _ => { });
        await using var _ = host;
        var spec = new TestMediaSpec(Seconds: 10, GopSeconds: 2, ExternalVobSubLanguage: "eng", Pattern: "color=c=black", VobSubIndex: index);
        bool Shown(int luma) => index ? Math.Abs(luma - TestMedia.VobSubIndexLuma) < 30 : luma > 200;
        var (itemId, _, files) = await PlaybackHarness.AddGeneratedPartsAsync(host, admin, [spec, spec], Ct);
        var subtitleId = files[0].Streams.Single(s => s.Codec == "dvd_subtitle").Id;
        using var response = await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId, subtitleStreamId = subtitleId, deviceProfile = Profiles.Browser }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var decided = (await response.Content.ReadFromJsonAsync<DecideResponse>(PlaybackHarness.Json, Ct))!;
        Assert.Equal(PlaybackMode.Transcode, decided.Mode);
        Assert.True(decided.SubtitleBurned);

        var hls = new HlsClient(host, decided);
        var durations = await hls.SegmentsAsync(Ct);
        Assert.Equal(20, durations.Sum(), 0.2);
        var init = await hls.BytesAsync("init.mp4", Ct);
        // Zuerst Segment 2 (12 bis 18 s): Neustart mitten im Untertitel ab 11 s, der trotzdem zu sehen sein muss.
        var segments = new byte[durations.Count][];
        segments[2] = await hls.BytesAsync("2.m4s", Ct);
        var restart = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), [init, segments[2]], Ct);
        var box = TestMedia.VobSubBox;
        Assert.True(Shown(await HlsProbe.LumaAsync(restart, 0.3, box, Ct)), "subtitle missing after a restart inside it");
        for (var i = 0; i < durations.Count; i++)
            segments[i] ??= await hls.BytesAsync($"{i}.m4s", Ct);

        var probe = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), [init, .. segments], Ct);
        foreach (var (second, shown) in new[] { (0.5, false), (1.5, true), (3.5, false), (5.5, true), (11.5, true), (13.5, false), (15.5, true), (17.5, false) })
        {
            var luma = await HlsProbe.LumaAsync(probe, second, box, Ct);
            Assert.True(shown ? Shown(luma) : luma < 50, $"at {second} s: luma {luma}, subtitle expected {shown}");
        }
    }

    [Theory]
    [MemberData(nameof(KindsAndGops))]
    public async Task Remux_segments_follow_keyframes_and_stay_gapless_across_seeks(DatabaseKind kind, int gop)
    {
        var (host, admin) = await StartAsync(kind, TestDoubles.UseMode(PlaybackMode.Remux), TranscodeCollection.ContentReadRate,
            ("Transcode:SegmentsAhead", "2"));
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 60, GopSeconds: gop, AudioLanguages: ["ger", "eng"],
            EmbeddedSubtitleLanguage: "eng"), Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        Assert.Equal(PlaybackMode.Remux, decided.Mode);
        var hls = new HlsClient(host, decided);

        var durations = await hls.SegmentsAsync(Ct);
        // Grenzen an Keyframes ≥ 6 s (H-5): 2-s-GOP → 6 s, 10-s-GOP → 10 s.
        var expected = gop == 2 ? 6.0 : 10.0;
        Assert.Equal((int)Math.Ceiling(60 / expected), durations.Count);
        Assert.All(durations.SkipLast(1), d => Assert.Equal(expected, d, 0.01));
        Assert.Equal(60, durations.Sum(), 0.1);

        var manager = host.Service<TranscodeManager>();
        var parts = new byte[durations.Count][];
        var init = await hls.BytesAsync("init.mp4", Ct);
        parts[0] = await hls.BytesAsync("0.m4s", Ct);
        // Seek weit nach vorn: neuer Prozess ab genau diesem Segment.
        var far = durations.Count - 1;
        parts[far] = await hls.BytesAsync($"{far}.m4s", Ct);
        if (gop == 2)
            Assert.Equal(far, manager.Inspect(decided.SessionId)!.RunStartSegment);
        for (var i = 1; i < far; i++)
            parts[i] = await hls.BytesAsync($"{i}.m4s", Ct);

        var probe = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), [init, .. parts], Ct);
        Assert.Equal("h264,video;aac,audio", await HlsProbe.StreamsAsync(probe, Ct));
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 60);

        // Das letzte Segment beginnt mit dem Keyframe an seiner Grenze (Zeit der Quelle + fester Versatz).
        var last = await HlsProbe.PacketsAsync(await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), [init, parts[far]], Ct), Ct);
        var firstVideo = last.First(p => p.Stream == 0);
        Assert.True(firstVideo.Key);
        Assert.Equal(durations.Take(far).Sum() + HlsCommand.TimestampOffset, firstVideo.Pts, 0.05);
    }

    public static TheoryData<PlaybackMode, string> ModesAndContainers => new()
    {
        { PlaybackMode.Remux, "mkv" },
        { PlaybackMode.Remux, "mp4" },
        { PlaybackMode.Transcode, "mkv" },
    };

    [Theory]
    [MemberData(nameof(ModesAndContainers))]
    public async Task The_first_fragment_starts_audio_no_earlier_than_video(PlaybackMode mode, string container)
    {
        // Pure FFmpeg behaviour, independent of the database provider. Without the priming filter audio started at 0.979.
        var (host, admin) = await StartAsync(DatabaseKind.Sqlite, TestDoubles.UseMode(mode));
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Container: container, Seconds: 8), Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        Assert.Equal(mode, decided.Mode);
        var hls = new HlsClient(host, decided);
        await hls.SegmentsAsync(Ct);

        var probe = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"),
            [await hls.BytesAsync("init.mp4", Ct), await hls.BytesAsync("0.m4s", Ct)], Ct);
        Assert.Equal("h264,video;aac,audio", await HlsProbe.StreamsAsync(probe, Ct));
        var packets = await HlsProbe.PacketsAsync(probe, Ct);
        Assert.Equal(HlsCommand.TimestampOffset, packets.Where(p => p.Stream == 0).Min(p => p.Pts), 3);
        Assert.Equal(HlsCommand.TimestampOffset, packets.Where(p => p.Stream == 1).Min(p => p.Pts), 3);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Transcode_delivers_playable_h264_aac_with_the_chosen_audio_and_reports_the_encoder(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind, TestDoubles.UseMode(PlaybackMode.Transcode));
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 20, AudioLanguages: ["ger", "eng"],
            EmbeddedSubtitleLanguage: "eng", ExternalSubtitleLanguage: "ger"), Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        Assert.Equal(PlaybackMode.Transcode, decided.Mode);
        var hls = new HlsClient(host, decided);

        var durations = await hls.SegmentsAsync(Ct);
        Assert.Equal([6, 6, 6, 2], durations.Select(d => Math.Round(d)).ToList());
        var parts = new List<byte[]> { await hls.BytesAsync("init.mp4", Ct) };
        for (var i = 0; i < durations.Count; i++)
            parts.Add(await hls.BytesAsync($"{i}.m4s", Ct));

        var manager = host.Service<TranscodeManager>();
        Assert.Equal("libx264", manager.Inspect(decided.SessionId)!.Encoder);
        var probe = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"), parts, Ct);
        Assert.Equal("h264,video;aac,audio", await HlsProbe.StreamsAsync(probe, Ct));
        var packets = await HlsProbe.PacketsAsync(probe, Ct);
        HlsProbe.AssertGapless(packets, 20);
        // Keyframes genau an den Segmentgrenzen (forced), keine weiteren.
        Assert.Equal([0, 6, 12, 18], packets.Where(p => p.Stream == 0 && p.Key).Select(p => Math.Round(p.Pts - HlsCommand.TimestampOffset, 1)).ToList());

        var status = (await (await host.SendAsync(HttpMethod.Get, "/api/v1/system/transcoding", admin.AccessToken, Ct))
            .Content.ReadFromJsonAsync<TranscodingStatus>(PlaybackHarness.Json, Ct))!;
        Assert.True(status.UsedBytes > 0);
        Assert.Contains("libx264", status.VideoEncoders);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Forced_text_subtitle_is_burned_in(DatabaseKind kind)
    {
        if (!new FfmpegFeatures().Filters.Contains("subtitles"))
            Assert.Skip("ffmpeg without libass (subtitles filter), e.g. Homebrew; jellyfin-ffmpeg has it.");
        var (host, admin) = await StartAsync(kind, TestDoubles.UseDecision(input =>
            FixedDecider.For(input, PlaybackMode.Transcode) with { Burn = true, SubtitleStreamId = input.SubtitleStreamId }));
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 8, EmbeddedSubtitleLanguage: "eng"), Ct);
        var response = await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, subtitleStreamId = media.SubtitleId, deviceProfile = Profiles.Browser }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var decided = (await response.Content.ReadFromJsonAsync<DecideResponse>(PlaybackHarness.Json, Ct))!;
        var hls = new HlsClient(host, decided);
        var probe = await HlsProbe.WriteAsync(Path.Combine(host.Database.Root, "probe"),
            [await hls.BytesAsync("init.mp4", Ct), await hls.BytesAsync("0.m4s", Ct)], Ct);
        Assert.StartsWith("h264,video", await HlsProbe.StreamsAsync(probe, Ct), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Throttle_holds_segments_ahead_and_window_deletes_behind(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind, TestDoubles.UseMode(PlaybackMode.Remux), ("Transcode:SegmentsAhead", "2"), ("Transcode:KeepBehindSeconds", "30"));
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 90), Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        var hls = new HlsClient(host, decided);
        var manager = host.Service<TranscodeManager>();
        var folder = Path.Combine(host.Database.Root, "transcode", decided.SessionId.ToString("D"));

        await hls.SegmentsAsync(Ct);
        await hls.BytesAsync("init.mp4", Ct);
        await hls.BytesAsync("0.m4s", Ct);
        if (ProcessSignals.CanThrottle)
        {
            var throttled = await WaitAsync(() => manager.Inspect(decided.SessionId) is { Throttled: true }, TimeSpan.FromSeconds(15));
            Assert.True(throttled, "FFmpeg was never paused");
            var produced = Fragments(folder);
            // 2-s-GOP: drei Fragmente je Segment; Abspielpunkt 0 + SegmentsAhead 2 → höchstens Segment 2 fertig, Segment 3 angefangen.
            Assert.InRange(produced, 3, 4 * 3);
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            Assert.Equal(produced, Fragments(folder));
        }
        else
        {
            // macOS (ProcessSignals): kein SIGSTOP, es bremst nur -readrate 2 nach dem Burst von 12 s.
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            Assert.False(manager.Inspect(decided.SessionId)!.Throttled);
        }
        Assert.True(Fragments(folder) < 45, "the whole file was written");

        // Abspielpunkt weit vorn (Seek): Fenster löscht alles, was mehr als 30 s davor endet.
        await hls.BytesAsync("10.m4s", Ct);
        await manager.SweepAsync(Ct);
        Assert.False(File.Exists(Path.Combine(folder, HlsCommand.FragmentFile(0))));
        Assert.True(File.Exists(Path.Combine(folder, HlsCommand.FragmentFile(30))));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Space_limit_rejects_new_sessions_and_processes_but_keeps_the_running_one(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind, TestDoubles.UseMode(PlaybackMode.Remux), ("Transcode:MaxSizeGb", "0.0005"));
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 60), Ct);
        var second = await host.LoginAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, Ct, Guid.NewGuid());
        var third = await host.LoginAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, Ct, Guid.NewGuid());

        var running = new HlsClient(host, await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct));
        var waiting = new HlsClient(host, await PlaybackHarness.DecideAsync(host, second, media.ItemId, Ct));
        await running.BytesAsync("init.mp4", Ct);
        await running.BytesAsync("0.m4s", Ct);
        var manager = host.Service<TranscodeManager>();
        Assert.True(await WaitAsync(() => manager.Status().UsedBytes > 0.0005 * 1024 * 1024 * 1024, TimeSpan.FromSeconds(15)));

        var rejected = await PlaybackHarness.SendDecideAsync(host, third, new { itemId = media.ItemId, deviceProfile = Profiles.Mkv }, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal(PlaybackErrors.TranscodeSpace, await AuthHost.CodeAsync(rejected, Ct));
        await running.BytesAsync("1.m4s", Ct);

        using var blocked = await waiting.GetAsync("init.mp4", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal(PlaybackErrors.TranscodeSpace, await AuthHost.CodeAsync(blocked, Ct));
        var view = (await (await host.SendAsync(HttpMethod.Get, $"/api/v1/sessions/{waiting.SessionId}", second.AccessToken, Ct))
            .Content.ReadFromJsonAsync<SessionView>(PlaybackHarness.Json, Ct))!;
        Assert.Equal(SessionView.BlockedByTranscodeSpace, view.BlockedBy);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Stop_replace_idle_and_shutdown_end_the_processes(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind, TestDoubles.UseMode(PlaybackMode.Remux), ("Transcode:SegmentsAhead", "2"));
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 60), Ct);
        var manager = host.Service<TranscodeManager>();
        var root = Path.Combine(host.Database.Root, "transcode");

        // DELETE /sessions/{id} → Prozess weg, Ordner gelöscht.
        var first = new HlsClient(host, await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct));
        await first.BytesAsync("0.m4s", Ct);
        var pid = manager.Inspect(first.SessionId)!.ProcessId!.Value;
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{first.SessionId}", admin.AccessToken, Ct)).StatusCode);
        Assert.True(await WaitAsync(() => manager.Inspect(first.SessionId) is null && !Directory.Exists(Path.Combine(root, first.SessionId.ToString("D"))),
            TimeSpan.FromSeconds(10)));
        Assert.True(Exited(pid));

        // Zweites decide desselben Devices → die erste Session endet mit Replaced, ihr Prozess auch.
        var replaced = new HlsClient(host, await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct));
        await replaced.BytesAsync("0.m4s", Ct);
        pid = manager.Inspect(replaced.SessionId)!.ProcessId!.Value;
        var current = new HlsClient(host, await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct));
        Assert.True(await WaitAsync(() => manager.Inspect(replaced.SessionId) is null && !Directory.Exists(Path.Combine(root, replaced.SessionId.ToString("D"))),
            TimeSpan.FromSeconds(10)));
        Assert.True(Exited(pid));

        // 60 s ohne Abruf (Uhr des Hosts) → Prozess weg, der nächste Abruf startet neu.
        await current.BytesAsync("0.m4s", Ct);
        pid = manager.Inspect(current.SessionId)!.ProcessId!.Value;
        host.Clock.Advance(TimeSpan.FromSeconds(61));
        await manager.SweepAsync(Ct);
        Assert.False(manager.Inspect(current.SessionId)!.Running);
        Assert.True(Exited(pid));
        await current.BytesAsync("3.m4s", Ct);
        Assert.Equal(3, manager.Inspect(current.SessionId)!.RunStartSegment);
        Assert.True(manager.Inspect(current.SessionId)!.Running);

        // Shutdown-Schritt 3: alle Prozesse beendet, /transcode leer.
        pid = manager.Inspect(current.SessionId)!.ProcessId!.Value;
        // Live runs share the order (LiveRunShutdownStep); this test is about the transcode step.
        var step = host.Service<IEnumerable<IShutdownStep>>().OfType<TranscodeShutdownStep>().Single();
        await step.RunAsync(Ct);
        Assert.True(Exited(pid));
        Assert.Equal(0, manager.Status().Processes);
        Assert.Empty(Directory.EnumerateDirectories(root));
    }

    [Fact]
    public async Task Unavailable_segment_logs_run_state_without_paths_or_token()
    {
        // Ohne Wartezeit antwortet jeder Abruf eines noch nicht fertigen Segments mit 503 (Logs N-5, Diagnose eines Hängens).
        var (host, admin) = await PlaybackHarness.StartAsync(DatabaseKind.Sqlite, postgres, Ct, services =>
        {
            TestDoubles.UseMode(PlaybackMode.Remux)(services);
            services.AddSingleton(new TranscodeProcessOptions { Threads = 2, SegmentTimeout = TimeSpan.Zero });
        });
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 12), Ct);
        var hls = new HlsClient(host, await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct));

        using var response = await hls.GetAsync("1.m4s", Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var warning = Assert.Single(host.Host.Logs.Events, e => e.MessageTemplate.Text.StartsWith("Segment {Segment} for session", StringComparison.Ordinal));
        Assert.Equal(Serilog.Events.LogEventLevel.Warning, warning.Level);
        Assert.Equal("1", warning.Properties["Segment"].ToString());
        Assert.Equal(hls.SessionId.ToString(), warning.Properties["SessionId"].ToString().Trim('"'));
        Assert.Equal("\"timeout\"", warning.Properties["Reason"].ToString());
        Assert.Equal("1", warning.Properties["RunStartSegment"].ToString());
        foreach (var name in new[] { "Produced", "Paused", "HasExited", "ExitCode", "RunSeconds", "HighestRequested", "WaitMs", "Pauses", "Resumes",
            "FragmentAgeSeconds" })
            Assert.True(warning.Properties.ContainsKey(name), name);
        var rendered = warning.RenderMessage();
        Assert.DoesNotContain('/', rendered);
        Assert.DoesNotContain(hls.Token, rendered, StringComparison.Ordinal);
        Assert.NotNull(host.Service<TranscodeManager>().Inspect(hls.SessionId)?.RunSeconds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Failing_hardware_encoder_falls_back_to_software_with_one_notice(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind, services =>
        {
            TestDoubles.UseMode(PlaybackMode.Transcode)(services);
            services.AddSingleton<ITranscodeCapabilities>(new FakeNvenc());
        });
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 12), Ct);
        var second = await host.LoginAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, Ct, Guid.NewGuid());
        var manager = host.Service<TranscodeManager>();

        foreach (var tokens in new[] { admin, second })
        {
            var hls = new HlsClient(host, await PlaybackHarness.DecideAsync(host, tokens, media.ItemId, Ct));
            await hls.BytesAsync("0.m4s", Ct);
            Assert.Equal("libx264", manager.Inspect(hls.SessionId)!.Encoder);
        }

        var notices = (await (await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", admin.AccessToken, Ct))
            .Content.ReadFromJsonAsync<List<AdminNoticeView>>(PlaybackHarness.Json, Ct))!;
        var fallback = Assert.Single(notices, n => n.Code == PlaybackNotices.EncoderFallback);
        Assert.Equal("h264_nvenc", fallback.Scope);
        Assert.Equal(2, fallback.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Failing_hardware_decode_falls_back_to_software_decoding_then_encoder_with_one_notice_each(DatabaseKind kind)
    {
        // Ohne GPU scheitert -hwaccel cuda beim Öffnen („Device creation failed“), danach der NVENC-Encoder (kein Gerät).
        var (host, admin) = await StartAsync(kind, services =>
        {
            TestDoubles.UseMode(PlaybackMode.Transcode)(services);
            services.AddSingleton<ITranscodeCapabilities>(new FakeNvenc(hardwareDecode: true));
        });
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 12), Ct);
        var second = await host.LoginAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, Ct, Guid.NewGuid());
        var manager = host.Service<TranscodeManager>();

        foreach (var tokens in new[] { admin, second })
        {
            var hls = new HlsClient(host, await PlaybackHarness.DecideAsync(host, tokens, media.ItemId, Ct));
            await hls.BytesAsync("0.m4s", Ct);
            var snapshot = manager.Inspect(hls.SessionId)!;
            Assert.Equal("libx264", snapshot.Encoder);
            Assert.False(snapshot.HardwareDecode);
        }

        var notices = (await (await host.SendAsync(HttpMethod.Get, "/api/v1/admin/notices", admin.AccessToken, Ct))
            .Content.ReadFromJsonAsync<List<AdminNoticeView>>(PlaybackHarness.Json, Ct))!;
        var decoder = Assert.Single(notices, n => n.Code == PlaybackNotices.DecoderFallback);
        Assert.Equal(TranscodeManager.HardwareDecodeAccel, decoder.Scope);
        Assert.Equal(2, decoder.Count);
        Assert.Equal(2, Assert.Single(notices, n => n.Code == PlaybackNotices.EncoderFallback).Count);
        Assert.Contains(host.Host.Logs.Events, e => e.MessageTemplate.Text.StartsWith("Hardware decoding failed", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Stream_checks_token_and_session_and_never_logs_the_token(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind, TestDoubles.UseMode(PlaybackMode.Remux));
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Seconds: 12), Ct);
        var second = await host.LoginAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, Ct, Guid.NewGuid());
        var mine = new HlsClient(host, await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct));
        var other = new HlsClient(host, await PlaybackHarness.DecideAsync(host, second, media.ItemId, Ct));

        await mine.SegmentsAsync(Ct);
        await mine.BytesAsync("0.m4s", Ct);
        Assert.DoesNotContain(host.Host.Logs.RenderedWithProperties(), l => l.Contains(mine.Token, StringComparison.Ordinal)
            || l.Contains(Uri.EscapeDataString(mine.Token), StringComparison.Ordinal));

        // Fremde Session im Pfad mit eigenem Token (IDOR, §10) und kaputtes Token → 401.
        var foreign = await PlaybackHarness.GetAnonymousAsync(host, $"api/v1/stream/{other.SessionId}/{Uri.EscapeDataString(mine.Token)}/main.m3u8", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, foreign.StatusCode);
        var broken = await PlaybackHarness.GetAnonymousAsync(host, $"api/v1/stream/{mine.SessionId}/garbage/main.m3u8", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, broken.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.GetAsync("999.m4s", Ct)).StatusCode);

        // Beendete Session → 401 playback.session_ended.
        await host.SendAsync(HttpMethod.Delete, $"/api/v1/sessions/{mine.SessionId}", admin.AccessToken, Ct);
        var ended = await mine.GetAsync("main.m3u8", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Assert.Equal(PlaybackErrors.SessionEnded, await AuthHost.CodeAsync(ended, Ct));
    }

    private static int Fragments(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "f*.m4s").Count() : 0;

    private static bool Exited(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, TimeSpan timeout)
    {
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < timeout)
        {
            if (condition())
                return true;
            await Task.Delay(50, Ct);
        }
        return condition();
    }

    /// <summary>Behauptet NVENC (Gerät und Encoder da), der Start scheitert dann echt (kein CUDA bzw. Encoder fehlt).</summary>
    private sealed class FakeNvenc(bool hardwareDecode = false) : ITranscodeCapabilities
    {
        public TranscodeCapabilities Current { get; } = new("nvenc", ["h264_nvenc", "libx264"], true, [VideoCodecs.H264], hardwareDecode);
    }
}
