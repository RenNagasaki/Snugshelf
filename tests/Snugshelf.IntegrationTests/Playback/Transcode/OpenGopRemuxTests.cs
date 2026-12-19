using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.IntegrationTests.Playback.Transcode;

/// <summary>
/// Remux of an open-GOP source (plan 2026-11-30-player-playback-fixes, T3): every fragment carries the presentation times
/// of the source plus <see cref="HlsCommand.TimestampOffset"/>, each exactly once, from the start and after restarts. Before
/// the fix the mp4 muxer set the keyframe of every later fragment to the end of the previous one (a leading picture's
/// time), WebKit dropped it and stalled. Only SQLite: the database plays no part, FFmpeg is the subject.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class OpenGopRemuxTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Matroska stores milliseconds, the fMP4 timescale is finer.</summary>
    private const double Tolerance = 0.001 + 1e-6;

    public static TheoryData<string, string> CodecsAndContainers => new()
    {
        { "hevc", "mkv" },
        { "h264", "mkv" },
        { "hevc", "mp4" },
        { "h264", "mp4" },
    };

    [Theory]
    [MemberData(nameof(CodecsAndContainers))]
    public async Task Remux_keeps_source_presentation_times_from_the_start_and_after_restarts(string codec, string container)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(DatabaseKind.Sqlite, postgres, Ct, services =>
        {
            TestDoubles.UseDecision(input => FixedDecider.For(input, PlaybackMode.Remux) with
            {
                VideoCodec = codec == "hevc" ? VideoCodecs.Hevc : VideoCodecs.H264,
            })(services);
            services.AddSingleton(new TranscodeProcessOptions { Threads = 2, ReadRate = TranscodeCollection.ContentReadRate });
        }, [("Transcode:SegmentsAhead", "2")]);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Container: container, Seconds: 40, GopSeconds: 2, OpenGop: codec), Ct);
        var source = await SourceVideoAsync(media.Path!);
        var sourceKeys = source.Where(p => p.Key).Select(p => p.Pts).ToList();
        Assert.True(source.Any(p => !p.Key && sourceKeys.Any(k => k > 0 && p.Pts < k && p.Dts > sourceKeys.Last(x => x < k))),
            "the source has no leading pictures, the test would prove nothing");

        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        Assert.Equal(PlaybackMode.Remux, decided.Mode);
        var hls = new HlsClient(host, decided);
        var durations = await hls.SegmentsAsync(Ct);
        var manager = host.Service<TranscodeManager>();
        var init = await hls.BytesAsync("init.mp4", Ct);
        var segments = new byte[durations.Count][];
        segments[0] = await hls.BytesAsync("0.m4s", Ct);
        // Seek far ahead, then back behind the burst of the first run: two runs that start inside the file.
        var far = durations.Count - 1;
        segments[far] = await hls.BytesAsync($"{far}.m4s", Ct);
        Assert.Equal(far, manager.Inspect(decided.SessionId)!.RunStartSegment);
        const int back = 3;
        segments[back] = await hls.BytesAsync($"{back}.m4s", Ct);
        Assert.Equal(back, manager.Inspect(decided.SessionId)!.RunStartSegment);
        foreach (var i in Enumerable.Range(back + 1, far - back - 1).Concat(Enumerable.Range(1, back - 1)))
            segments[i] = await hls.BytesAsync($"{i}.m4s", Ct);

        var fragments = segments.SelectMany(Fragments).ToList();
        Assert.Equal(sourceKeys.Count, fragments.Count);
        var folder = Path.Combine(host.Database.Root, "probe");
        var output = new List<double>();
        for (var i = 0; i < fragments.Count; i++)
        {
            var packets = await HlsProbe.PacketsAsync(await HlsProbe.WriteAsync(folder, [init, fragments[i]], Ct), Ct);
            var video = packets.Where(p => p.Stream == 0).ToList();
            var expected = sourceKeys[i] + HlsCommand.TimestampOffset;
            Assert.True(video[0].Key && Math.Abs(video[0].Pts - expected) <= Tolerance,
                $"fragment {i} starts with {(video[0].Key ? "keyframe" : "non-keyframe")} at {Format(video[0].Pts)}, expected keyframe at {Format(expected)}");
            output.AddRange(video.Select(p => p.Pts));
        }

        var expectedTimes = source.Select(p => p.Pts + HlsCommand.TimestampOffset).Order().ToList();
        output.Sort();
        var mismatches = Mismatches(expectedTimes, output);
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} presentation times differ from the source: {string.Join("; ", mismatches.Take(8))}");
    }

    [Fact]
    public async Task Pre_roll_fragment_of_a_restart_never_replaces_a_fragment_an_earlier_run_wrote()
    {
        var (host, admin) = await PlaybackHarness.StartAsync(DatabaseKind.Sqlite, postgres, Ct, services =>
        {
            TestDoubles.UseDecision(input => FixedDecider.For(input, PlaybackMode.Remux) with { VideoCodec = VideoCodecs.Hevc })(services);
            services.AddSingleton(new TranscodeProcessOptions { Threads = 2 });
        }, [("Transcode:SegmentsAhead", "2")]);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, new TestMediaSpec(Container: "mkv", Seconds: 40, GopSeconds: 2, OpenGop: "hevc"), Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        var hls = new HlsClient(host, decided);
        var durations = await hls.SegmentsAsync(Ct);
        var manager = host.Service<TranscodeManager>();
        await hls.BytesAsync("init.mp4", Ct);
        await hls.BytesAsync("0.m4s", Ct);
        var first = await hls.BytesAsync("1.m4s", Ct);

        await hls.BytesAsync($"{durations.Count - 1}.m4s", Ct);
        Assert.Equal(durations.Count - 1, manager.Inspect(decided.SessionId)!.RunStartSegment);
        // The run for segment 2 pre-rolls the last fragment of segment 1, which the first run already wrote.
        await hls.BytesAsync("2.m4s", Ct);
        Assert.Equal(2, manager.Inspect(decided.SessionId)!.RunStartSegment);
        var again = await hls.BytesAsync("1.m4s", Ct);

        Assert.Equal(2, manager.Inspect(decided.SessionId)!.RunStartSegment);
        Assert.True(first.AsSpan().SequenceEqual(again), "segment 1 changed after the restart at segment 2");
    }

    /// <summary>Video packets of the source in decode order (PTS, DTS, keyframe).</summary>
    private static async Task<IReadOnlyList<ProbedPacket>> SourceVideoAsync(string path)
    {
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,dts_time,flags",
            "-of", "csv=p=0", path], TimeSpan.FromMinutes(1), Ct);
        Assert.True(result.ExitCode == 0, result.Errors);
        return [.. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line =>
        {
            var p = line.Split(',');
            var dts = double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
            return new ProbedPacket(0, double.Parse(p[0], CultureInfo.InvariantCulture), dts, 0, p[2].Contains('K', StringComparison.Ordinal));
        })];
    }

    /// <summary>Splits a segment into its fragments: top-level boxes, a new fragment at <c>styp</c> or at a second <c>moof</c>.</summary>
    private static IEnumerable<byte[]> Fragments(byte[] segment)
    {
        var fragments = new List<byte[]>();
        var start = 0;
        var hasMoof = false;
        var offset = 0;
        while (offset + 8 <= segment.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(offset));
            var type = Encoding.ASCII.GetString(segment, offset + 4, 4);
            if (size == 1)
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(segment.AsSpan(offset + 8));
            else if (size == 0)
                size = segment.Length - offset;
            Assert.True(size >= 8 && offset + size <= segment.Length, $"broken box {type} at {offset}");
            if (hasMoof && type is "styp" or "moof")
            {
                fragments.Add(segment[start..offset]);
                start = offset;
                hasMoof = false;
            }
            hasMoof |= type == "moof";
            offset += (int)size;
        }
        Assert.Equal(segment.Length, offset);
        if (hasMoof)
            fragments.Add(segment[start..]);
        return fragments;
    }

    /// <summary>Pairs both sorted lists; every pair further apart than <see cref="Tolerance"/> or without a partner is reported.</summary>
    private static List<string> Mismatches(IReadOnlyList<double> expected, IReadOnlyList<double> actual)
    {
        var mismatches = new List<string>();
        int e = 0, a = 0;
        while (e < expected.Count || a < actual.Count)
        {
            if (e < expected.Count && a < actual.Count && Math.Abs(expected[e] - actual[a]) <= Tolerance)
            {
                e++;
                a++;
            }
            else if (a >= actual.Count || (e < expected.Count && expected[e] < actual[a]))
            {
                mismatches.Add($"missing {Format(expected[e++])}");
            }
            else
            {
                mismatches.Add($"unexpected {Format(actual[a++])}");
            }
        }
        return mismatches;
    }

    private static string Format(double seconds) => seconds.ToString("0.000000", CultureInfo.InvariantCulture);
}
