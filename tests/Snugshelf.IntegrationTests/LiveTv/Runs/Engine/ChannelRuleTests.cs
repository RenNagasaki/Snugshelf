using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.LiveTv.Schedule.Api;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// Channel rules visible in a real run (work package Scope 2): the audio language picks the track (with loudnorm), the
/// logo is burned into its corner (<c>Intermittent</c> only at a content program's start, never on a filler), a text
/// subtitle shows at the right output time after a tune-in into a program with an in-point, and a purged running
/// program turns to the slate at the next unpublished grid point. Real FFmpeg, both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class ChannelRuleTests(PostgresFixture postgres)
{
    private const string LogoHash = "0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f0f";

    private static readonly (int X, int Y, int Width, int Height) LogoCorner = (9, 9, 14, 14);

    private static readonly (int X, int Y, int Width, int Height) OppositeCorner = (297, 157, 14, 14);

    private static readonly (int X, int Y, int Width, int Height) TextLine = (110, 158, 100, 18);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_audio_language_rule_picks_the_track_and_applies_from_the_next_program(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var media = await rig.AddMediaAsync("Two tracks", new LiveMediaSpec(40, AudioLanguages: ["eng", "ger"]));
        await rig.ReplaceProgramsAsync([(media, 30, 0, ProgramRole.Content), (media, 30, 0, ProgramRole.Content)]);
        await rig.EditChannelAsync(c => c.AudioLanguage = "ger");
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();
        var first = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 3);

        await rig.EditChannelAsync(c => c.AudioLanguage = "eng");
        await rig.MoveToAsync(rig.At(13));
        var later = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 5);

        var ger = await rig.ProbeFileAsync(live.Url, [first.Segments.Single(s => s.Sequence == 2)]);
        var eng = await rig.ProbeFileAsync(live.Url, [later.Segments.Single(s => s.Sequence == 5)]);
        Assert.Equal(550, await LiveProbe.DominantAsync(ger, [440, 550], Ct));
        Assert.Equal(440, await LiveProbe.DominantAsync(eng, [440, 550], Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_intermittent_logo_shows_at_a_content_programs_start_only_and_never_on_a_filler(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var black = await rig.AddMediaAsync("Black", new LiveMediaSpec(30, Pattern: "color=c=black"));
        await rig.ReplaceProgramsAsync([(black, 24, 0, ProgramRole.Content), (black, 24, 0, ProgramRole.PostRoll)]);
        await AddLogoAsync(rig, LogoMode.Intermittent);
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();
        var first = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 3);
        await rig.MoveToAsync(rig.At(18));
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 6);

        var (start, startOpposite) = await CornersAsync(rig, live.Url, first, 0);
        var (later, laterOpposite) = await CornersAsync(rig, live.Url, first, 3);
        var (filler, _) = await CornersAsync(rig, live.Url, playlist, 5);
        Assert.True(start > 150, $"logo corner at the content start: {start}");
        Assert.True(later < 40, $"logo corner 18 s into the content program: {later}");
        Assert.True(filler < 40, $"logo corner on the filler: {filler}");
        Assert.True(startOpposite < 40 && Math.Abs(startOpposite - laterOpposite) <= 3, $"opposite corner {startOpposite} / {laterOpposite}");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_always_logo_shows_on_content_and_filler(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var black = await rig.AddMediaAsync("Black", new LiveMediaSpec(30, Pattern: "color=c=black"));
        await rig.ReplaceProgramsAsync([(black, 18, 0, ProgramRole.Content), (black, 18, 0, ProgramRole.PostRoll)]);
        await AddLogoAsync(rig, LogoMode.Always);
        await rig.MoveToAsync(rig.At(1));
        var live = await rig.PlayLiveAsync();
        await rig.MoveToAsync(rig.At(7));
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 4);

        var (content, contentOpposite) = await CornersAsync(rig, live.Url, playlist, 2);
        var (filler, fillerOpposite) = await CornersAsync(rig, live.Url, playlist, 4);
        Assert.True(content > 150 && filler > 150, $"logo corner {content} / {filler}");
        Assert.True(contentOpposite < 40 && fillerOpposite < 40, $"opposite corner {contentOpposite} / {fillerOpposite}");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_text_subtitle_cue_shows_at_its_output_time_after_a_tune_in_into_a_program_with_an_in_point(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        if (!rig.Host.Service<FfmpegFeatures>().Filters.Contains("subtitles"))
            Assert.Skip("ffmpeg without libass (subtitles filter).");
        var source = await rig.AddMediaAsync("Subtitled", new LiveMediaSpec(45, Pattern: "color=c=black", Cues: [(32, 34)], SubtitleLanguage: "eng"));
        // Program [5 s, 25 s) plays source [30 s, 50 s); the run starts at cell 1 (6 s) = program offset 1 s = source 31 s.
        await rig.ReplaceProgramsAsync([(null, 5, 0, ProgramRole.Fallback), (source, 15, 30, ProgramRole.Content)]);
        await rig.EditChannelAsync(c => (c.SubtitleRule, c.SubtitleLanguage) = (ChannelSubtitleRule.Language, "eng"));
        await rig.MoveToAsync(rig.At(13));
        var live = await rig.PlayLiveAsync();
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments.Any(s => s.Sequence == 1));
        Assert.Equal(rig.At(6), playlist.Segments.Single(s => s.Sequence == 1).ProgramDateTime);

        var probe = await rig.ProbeFileAsync(live.Url, [playlist.Segments.Single(s => s.Sequence == 1)]);
        // Segment 1 starts at channel 6 s = source 31 s, so the cue [32 s, 34 s) covers [1 s, 3 s) of the segment. The box
        // hugs the bottom-centred text line: in a wider box the thin glyphs average out (luma 2, measured).
        var luma = await LumasAsync(probe, [0.5, 1.5, 2.5, 3.5], TextLine);
        Assert.True(luma[1] > 20 && luma[2] > 20 && luma[0] < 5 && luma[3] < 5,
            $"text line luma at source 31.5/32.5/33.5/34.5 s: {string.Join('/', luma)}");
        Assert.True(Math.Abs(await LiveProbe.AudioStartOffsetAsync(probe, Ct)) <= LiveProbe.AacFrameSeconds, "audio and video of segment 1 start apart");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_external_vobsub_burns_in_at_its_output_time_after_a_tune_in_into_a_program_with_an_in_point(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var source = await rig.AddMediaAsync("VobSub", new LiveMediaSpec(45, Pattern: "color=c=black", VobSubLanguage: "eng"));
        // As in the text case the run starts at source 31 s; the VobSub cues start every 4 s from 1 s, one at 33 s for 2 s.
        await rig.ReplaceProgramsAsync([(null, 5, 0, ProgramRole.Fallback), (source, 15, 30, ProgramRole.Content)]);
        await rig.EditChannelAsync(c => (c.SubtitleRule, c.SubtitleLanguage) = (ChannelSubtitleRule.Language, "eng"));
        await rig.MoveToAsync(rig.At(13));
        var live = await rig.PlayLiveAsync();
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments.Any(s => s.Sequence == 1));

        var probe = await rig.ProbeFileAsync(live.Url, [playlist.Segments.Single(s => s.Sequence == 1)]);
        // The cue [33 s, 35 s) covers [2 s, 4 s) of the segment. Samples stay off the cue start: FFmpeg overlays the first
        // image cue of a process one frame late (also with -copyts and no seek, measured on jellyfin-ffmpeg 8.1.3).
        var luma = await LumasAsync(probe, [1.5, 2.5, 3.5, 4.5], (120, 60, 80, 40));
        Assert.True(luma[1] > 150 && luma[2] > 150 && luma[0] < 40 && luma[3] < 40,
            $"VobSub box luma at source 32.5/33.5/34.5/35.5 s: {string.Join('/', luma)}");
        Assert.True(Math.Abs(await LiveProbe.AudioStartOffsetAsync(probe, Ct)) <= LiveProbe.AacFrameSeconds, "audio and video of segment 1 start apart");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_purged_running_program_turns_to_the_slate_at_the_next_unpublished_grid_point(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres);
        var bright = await rig.AddMediaAsync("Bright", new LiveMediaSpec(40, Pattern: "color=c=white"));
        var rows = await rig.ReplaceProgramsAsync([(bright, 40, 0, ProgramRole.Content)]);
        await rig.MoveToAsync(rig.At(2));
        var live = await rig.PlayLiveAsync();
        await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 3);
        await using (var db = await rig.Host.DbAsync(Ct))
        {
            var row = await db.ChannelPrograms.FindAsync([rows[0].Id], Ct);
            row!.ItemId = null;
            row.MediaVersionId = null;
            await db.SaveChangesAsync(Ct);
        }
        await rig.SweepAsync();

        await rig.MoveToAsync(rig.At(8));
        var playlist = await rig.PlaylistUntilAsync(live.Url, p => p.Segments[^1].Sequence == 4);
        var (before, _) = await CornersAsync(rig, live.Url, playlist, 3, (130, 70, 60, 40));
        var (after, _) = await CornersAsync(rig, live.Url, playlist, 4, (130, 70, 60, 40));
        Assert.True(before > 150, $"picture before the grid point: {before}");
        Assert.True(after < 40, $"slate after the grid point: {after}");
        Assert.Single(playlist.Segments.Select(s => s.Init).Distinct());
    }

    private static async Task<int[]> LumasAsync(string probe, IReadOnlyList<double> seconds, (int X, int Y, int Width, int Height) box)
    {
        var luma = new int[seconds.Count];
        for (var i = 0; i < seconds.Count; i++)
            luma[i] = await HlsProbe.LumaAsync(probe, seconds[i], box, Ct);
        return luma;
    }

    private static async Task AddLogoAsync(LiveRunRig rig, LogoMode mode)
    {
        var path = rig.Host.Service<ChannelLogoFiles>().PathOf(rig.ChannelId, LogoHash, "png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffmpeg!, ["-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "color=c=white:s=64x64",
            "-frames:v", "1", path], TimeSpan.FromMinutes(1), Ct);
        Assert.True(result.ExitCode == 0, result.Errors);
        await rig.EditChannelAsync(c => (c.LogoHash, c.LogoPosition, c.LogoMode) = (LogoHash, LogoPosition.TopLeft, mode));
    }

    /// <summary>Mean luma of the logo corner and the opposite corner (or <paramref name="box"/>) in the first frame of a segment.</summary>
    private static async Task<(int Corner, int Opposite)> CornersAsync(LiveRunRig rig, string url, ParsedPlaylist playlist, long sequence,
        (int X, int Y, int Width, int Height)? box = null)
    {
        var probe = await rig.ProbeFileAsync(url, [playlist.Segments.Single(s => s.Sequence == sequence)]);
        return (await HlsProbe.LumaAsync(probe, 0, box ?? LogoCorner, Ct), await HlsProbe.LumaAsync(probe, 0, OppositeCorner, Ct));
    }
}
