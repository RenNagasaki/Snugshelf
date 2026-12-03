using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// A real channel run (work package Scope 1 to 3, plan D-2, D-9, D-11, D-12): segments over boundaries between different
/// sources decode with the run's one init and are gapless, the playlist numbers follow the grid and the window follows the
/// schedule clock, a run never has more than two program processes, an init change gives exactly one discontinuity, an old
/// epoch and an unusable hardware setting still serve. Real FFmpeg, both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class ChannelRunTests(PostgresFixture postgres)
{
    private const double AacFrame = 1024.0 / 48_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Different_sources_play_gapless_with_one_init_and_the_window_follows_the_schedule_clock(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var film = await rig.AddMediaAsync("23.976", new LiveMediaSpec(10, Rate: "24000/1001", Width: 320, Height: 240));
        var surround = await rig.AddMediaAsync("5.1", new LiveMediaSpec(12, Width: 640, Height: 360, AudioChannels: 6));
        var anamorphic = await rig.AddMediaAsync("29.97 anamorphic", new LiveMediaSpec(10, Rate: "30000/1001", Width: 352, Height: 288,
            SampleAspect: "16:11", AudioChannels: 0));
        var bFrames = await rig.AddMediaAsync("B-frames", new LiveMediaSpec(10, Container: "mp4", Width: 480, Height: 270, BFrames: 3, StartTime: 2));
        await rig.ReplaceProgramsAsync([
            (film, 8, 0, ProgramRole.Content), (surround, 7.5, 1.3, ProgramRole.Content), (anamorphic, 8, 0, ProgramRole.Content),
            (bFrames, 8, 0, ProgramRole.Content), (null, 20, 0, ProgramRole.Fallback),
        ]);
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();
        // Cell 3 [18 s, 24 s) waits for the program at 23.5 s, which starts only once now + 18 s reaches 20.5 s.
        var first = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 2);
        AssertGrid(rig, first, 0, 2);

        await rig.MoveToAsync(rig.At(14));
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 5);
        AssertGrid(rig, playlist, 0, 5);
        Assert.Single(playlist.Segments.Select(s => s.Init).Distinct());
        Assert.DoesNotContain(playlist.Segments, s => s.Discontinuity);
        var probe = await rig.ProbeFileAsync(live.Url, playlist.Segments);
        Assert.Equal("h264,video;aac,audio", await HlsProbe.StreamsAsync(probe, Ct));
        Assert.Equal(["320x180"], await HlsProbe.FrameSizesAsync(probe, Ct));
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 36);
        Assert.Equal(0, rig.Run().Discontinuities);
        Assert.True(rig.Run().PeakProcesses <= 2);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_mid_program_start_of_a_source_without_audio_and_of_a_b_frame_mp4_starts_audio_and_video_together(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var grid = new SegmentGrid(rig.Epoch, 6);
        var silent = await rig.AddMediaAsync("No audio", new LiveMediaSpec(30, AudioChannels: 0));
        var bFrames = await rig.AddMediaAsync("B-frames", new LiveMediaSpec(30, Container: "mp4", BFrames: 3, StartTime: 1.5));
        foreach (var (media, at) in new[] { (silent, 13.0), (bFrames, 53.0) })
        {
            await rig.ReplaceProgramsAsync([(media, 30, 0, ProgramRole.Content), (null, 30, 0, ProgramRole.Fallback)], rig.At(at - 13));
            await rig.MoveToAsync(rig.At(at));
            var live = await rig.PlayLiveAsync();
            var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments.Count >= 2);
            var start = grid.StartOf(grid.CellOf(rig.At(at)) - 1);
            Assert.True(start > rig.At(at - 13), "the run starts inside the program");
            Assert.Equal(start, playlist.Segments[0].ProgramDateTime);
            var probe = await rig.ProbeFileAsync(live.Url, [playlist.Segments[0]]);
            var packets = await HlsProbe.PacketsAsync(probe, Ct);
            var video = packets.Where(p => p.Stream == 0).Min(p => p.Pts);
            var audio = packets.Where(p => p.Stream == 1).Min(p => p.Pts);
            Assert.True(Math.Abs(audio - video) <= AacFrame + 0.001, $"{media.Path}: video starts at {video:0.000}, audio at {audio:0.000}");
            Assert.Equal(1 + (start - rig.Epoch).TotalSeconds, video, 3);
            await rig.Runs.StopAsync(rig.ChannelId, LiveRunRig.Main, Ct);
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_clock_jump_of_60_s_keeps_at_most_two_program_processes_and_the_run_serves(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        await rig.MoveToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 3);

        await rig.MoveToAsync(rig.At(65));
        Assert.True(rig.Run().LiveProcessIds.Count <= 2);
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 13);
        Assert.True(rig.Run().LiveProcessIds.Count <= 2);
        Assert.True(rig.Run().PeakProcesses <= 2);
        // The clip [53 s, 56 s) ended before the cell of now (60 s): movie C starts at its own start inside cell 9.
        Assert.Equal(9, playlist.MediaSequence);
        Assert.Equal(rig.At(56), playlist.Segments[0].ProgramDateTime);
        AssertGrid(rig, playlist with { Segments = playlist.Segments.Skip(1).ToList(), MediaSequence = 10 }, 10, 13);
        var probe = await rig.ProbeFileAsync(live.Url, playlist.Segments);
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 28);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_forced_encoder_switch_at_the_second_program_gives_exactly_one_discontinuity_and_plays_across_it(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, options => options.ArgumentsHook = (index, arguments) =>
            index == 0 ? arguments : [.. arguments.Select(a => a == "high" ? "main" : a)]);
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();
        await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 2);
        await rig.MoveToAsync(rig.At(14));
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 5);

        var discontinuity = Assert.Single(playlist.Segments, s => s.Discontinuity);
        Assert.Equal(3, discontinuity.Sequence);
        Assert.Equal(rig.At(20), discontinuity.ProgramDateTime);
        Assert.Equal(4, discontinuity.Duration, 3);
        Assert.Equal(2, playlist.Segments.Select(s => s.Init).Distinct().Count());
        Assert.Equal(1, rig.Run().Discontinuities);
        Assert.Equal(1, playlist.Text.Split("#EXT-X-DISCONTINUITY\n").Length - 1);
        var before = await rig.ProbeFileAsync(live.Url, playlist.Segments.Where(s => s.Sequence < 3));
        var after = await rig.ProbeFileAsync(live.Url, playlist.Segments.Where(s => s.Sequence >= 3));
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(before, Ct), 18);
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(after, Ct), 16);

        // Cell 3 (the discontinuity) leaves the window: the playlist carries it in EXT-X-DISCONTINUITY-SEQUENCE instead.
        await rig.MoveToAsync(rig.At(40));
        var slid = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 9);
        Assert.Equal(4, slid.MediaSequence);
        Assert.Equal(1, slid.DiscontinuitySequence);
        Assert.DoesNotContain(slid.Segments, s => s.Discontinuity);
        Assert.Single(slid.Segments.Select(s => s.Init).Distinct());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_run_behind_real_time_logs_a_warning_with_the_last_ffmpeg_progress_line(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, options => options.ReadRate = 1, null,
            ("LiveTv:SegmentSeconds", "2"), ("LiveTv:AheadSeconds", "6"));
        var program = (await rig.Play.ProgramAtAsync(rig.At(0)))!;
        await rig.MoveToAsync(rig.At(1));
        await rig.PlayLiveAsync();
        await LiveRunRig.WaitForAsync(async () =>
        {
            await rig.SweepAsync();
            return rig.Run().ReadyCells.Contains(3);
        }, "cell 3 at real-time pace");

        // FFmpeg reads at real time; the schedule clock jumps to 20 s, so the running movie [0 s, 20 s) is behind now.
        await rig.MoveToAsync(rig.At(20));

        var warning = Assert.Single(rig.Host.Host.Messages.Split(Environment.NewLine), l => l.Contains("slower than real time", StringComparison.Ordinal));
        Assert.Contains($"at program {program.Id} (\"libx264\"): \"frame=", warning, StringComparison.Ordinal);
        Assert.Contains("speed=", warning, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Host.Database.Root, warning, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_channel_whose_epoch_lies_400_days_back_serves_decodable_gapless_segments(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var epoch = rig.Epoch.AddDays(-400);
        await rig.EditChannelAsync(c => c.Epoch = epoch);
        await rig.MoveToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();
        var grid = new SegmentGrid(epoch, 6);
        var last = grid.CellOf(rig.At(5 + 18));

        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == last);

        Assert.Equal(grid.CellOf(rig.At(0)), playlist.MediaSequence);
        Assert.Equal(rig.At(0), playlist.Segments[0].ProgramDateTime);
        var probe = await rig.ProbeFileAsync(live.Url, playlist.Segments);
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 6 * playlist.Segments.Count);
        Assert.Equal(6 * playlist.Segments.Count, await HlsProbe.DecodedAudioSecondsAsync(probe, Ct), 0.1);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unusable_hardware_encoder_falls_back_to_software_and_serves(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres,
            services: s => s.AddSingleton<ITranscodeCapabilities>(new FakeNvenc()));
        await rig.MoveToAsync(rig.At(5));
        var live = await rig.PlayLiveAsync();

        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 3);

        AssertGrid(rig, playlist, 0, 3);
        var probe = await rig.ProbeFileAsync(live.Url, playlist.Segments);
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 24);
        var started = rig.Run().ProgramsStarted;
        Assert.Equal(2, started.Count(id => id == started[0]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_paced_cold_start_behind_now_bursts_to_the_window_end_and_its_first_playlist_reaches_the_cell_before_it(DatabaseKind kind)
    {
        IReadOnlyList<string>? firstProcess = null;
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, options =>
        {
            options.ReadRate = 1;
            options.ArgumentsHook = (index, arguments) =>
            {
                if (index == 0)
                    firstProcess = arguments;
                return arguments;
            };
        });
        var movie = await rig.AddMediaAsync("Long", new LiveMediaSpec(60));
        await rig.ReplaceProgramsAsync([(movie, 60, 0, ProgramRole.Content), (null, 30, 0, ProgramRole.Fallback)]);
        // The run starts at cell 0, 11.5 s behind now; the window ends at the cell of now + 18 s = cell 4.
        await rig.MoveToAsync(rig.At(11.5));
        var live = await rig.PlayLiveAsync();

        var first = await rig.PlaylistAsync(live.Url);

        Assert.NotNull(firstProcess);
        var burst = firstProcess.ToList().IndexOf("-readrate_initial_burst");
        Assert.Equal("36", firstProcess[burst + 1]);
        Assert.Equal(0, first.MediaSequence);
        Assert.InRange(first.Segments[^1].Sequence, 3, 4);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_program_still_producing_after_the_window_let_go_of_its_first_cells_keeps_serving_its_playlist(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, options => options.ReadRate = 1, settings:
            [("LiveTv:WindowSegments", "3"), ("LiveTv:KeepSegments", "0")]);
        var movie = await rig.AddMediaAsync("Long", new LiveMediaSpec(90));
        await rig.ReplaceProgramsAsync([(movie, 90, 0, ProgramRole.Content), (null, 30, 0, ProgramRole.Fallback)]);
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();
        // The paced process runs on for about a minute; cell 0 leaves the window of three once cell 3 is ready.
        await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 3);

        var again = await rig.PlaylistAsync(live.Url);

        Assert.Single(rig.Run().LiveProcessIds);
        AssertGrid(rig, again, 1, 3);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_source_shorter_than_its_program_fills_the_boundary_cell_and_the_window_moves_on(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        // Containers often run longer than their video (audio tail): the program lasts 10.5 s, the video only 10 s.
        var shorter = await rig.AddMediaAsync("Shorter", new LiveMediaSpec(10));
        var next = await rig.AddMediaAsync("Next", new LiveMediaSpec(20));
        await rig.ReplaceProgramsAsync([
            (shorter, 10.5, 0, ProgramRole.Content), (next, 20, 0, ProgramRole.Content), (null, 30, 0, ProgramRole.Fallback),
        ]);
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();

        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 3);

        AssertGrid(rig, playlist, 0, 3);
        var probe = await rig.ProbeFileAsync(live.Url, playlist.Segments);
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, Ct), 24);
    }

    /// <summary>The media sequence is the grid cell of the first program date-time and every segment starts at its cell.</summary>
    private static void AssertGrid(LiveRunRig rig, ParsedPlaylist playlist, long first, long last)
    {
        var grid = new SegmentGrid(rig.Epoch, 6);
        Assert.Equal(first, playlist.MediaSequence);
        Assert.Equal(grid.CellOf(playlist.Segments[0].ProgramDateTime), playlist.MediaSequence);
        Assert.Equal(last, playlist.Segments[^1].Sequence);
        Assert.All(playlist.Segments, s => Assert.Equal(grid.StartOf(s.Sequence), s.ProgramDateTime));
    }

    private sealed class FakeNvenc : ITranscodeCapabilities
    {
        public TranscodeCapabilities Current { get; } = new("nvenc", ["h264_nvenc", "libx264"], true, [VideoCodecs.H264]);
    }
}
