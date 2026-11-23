using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.Transcoding;

/// <summary>Segmentgrenzen nach H-5 (<see cref="HlsPlan"/>): Remux an Keyframes ≥ 6 s, Transcode fest alle 6 s.</summary>
public sealed class HlsPlanTests
{
    private static KeyframeList Gop(double gop, double seconds, double start = 0) =>
        new(start, seconds, Enumerable.Range(0, (int)Math.Ceiling(seconds / gop)).Select(i => start + (i * gop)).ToList());

    [Fact]
    public void Two_second_gop_gives_six_second_segments_of_three_fragments()
    {
        var plan = HlsPlan.ForCopy(Gop(2, 30));
        Assert.Equal(5, plan.Segments.Count);
        Assert.All(plan.Segments, s => Assert.Equal(6, s.Duration, 3));
        Assert.Equal((3, 5), (plan.Segments[1].FirstFragment, plan.Segments[1].LastFragment));
        Assert.Equal(15, plan.FragmentCount);
    }

    [Fact]
    public void Ten_second_gop_gives_ten_second_segments()
    {
        var plan = HlsPlan.ForCopy(Gop(10, 35));
        Assert.Equal([10, 10, 10, 5], plan.Segments.Select(s => Math.Round(s.Duration, 3)).ToList());
        Assert.All(plan.Segments, s => Assert.Equal(s.FirstFragment, s.LastFragment));
    }

    [Fact]
    public void Uneven_gop_cuts_at_the_first_keyframe_six_seconds_after_the_previous_boundary()
    {
        var plan = HlsPlan.ForCopy(Gop(4, 40));
        Assert.Equal([0, 8, 16, 24, 32], plan.Segments.Select(s => s.Start).ToList());
        // Matroska rundet auf ms: ein Keyframe 1 ms vor 6 s gilt als Grenze.
        var rounded = HlsPlan.ForCopy(new KeyframeList(0, 12, [0, 3, 5.999, 9]));
        Assert.Equal([0, 5.999], rounded.Segments.Select(s => s.Start).ToList());
    }

    [Fact]
    public void Transcode_has_fixed_boundaries_and_forced_keyframes_from_the_start_segment()
    {
        var plan = HlsPlan.ForTranscode(1.5, 20);
        Assert.Equal([6, 6, 6, 2], plan.Segments.Select(s => Math.Round(s.Duration, 3)).ToList());
        Assert.Equal("13.5,19.5", plan.ForcedKeyframes(2));
        Assert.Equal(2, plan.SegmentAt(12.1));
        Assert.Equal(0, plan.SegmentAt(0));
        Assert.Equal(3, plan.SegmentAt(500));
    }

    [Fact]
    public void Playlist_is_vod_with_every_segment_and_the_init_map()
    {
        var text = HlsPlan.ForCopy(Gop(10, 25)).MediaPlaylist();
        Assert.Contains("#EXT-X-PLAYLIST-TYPE:VOD", text, StringComparison.Ordinal);
        Assert.Contains("#EXT-X-TARGETDURATION:10", text, StringComparison.Ordinal);
        Assert.Contains("#EXT-X-MAP:URI=\"init.mp4\"", text, StringComparison.Ordinal);
        Assert.Contains("#EXTINF:5.000000,\n2.m4s\n#EXT-X-ENDLIST", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_keyframes_the_copy_plan_falls_back_to_fixed_segments()
    {
        var plan = HlsPlan.ForCopy(new KeyframeList(0, 13, []));
        Assert.False(plan.VideoCopy);
        Assert.Equal(3, plan.Segments.Count);
    }
}
