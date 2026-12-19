using System.Globalization;
using System.Text;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Text of a live or shift playlist (plan D-2). URIs are relative to the playlist (<c>.../live.m3u8</c>):
/// <c>{initHash}/init.mp4</c> and <c>seg/{n}.m4s</c>, the same for the channel run and a shift stream.
/// </summary>
public static class LivePlaylist
{
    public static string InitUri(string initHash) => $"{initHash}/init.mp4";

    public static string SegmentUri(long sequence) => string.Create(CultureInfo.InvariantCulture, $"seg/{sequence}.m4s");

    /// <summary>
    /// <paramref name="discontinuitySequence"/> = discontinuities of segments already removed from the window; HLS
    /// requires the tag once one of them slid out, so it is written only when greater than 0.
    /// </summary>
    public static string Render(LiveWindow window, long discontinuitySequence = 0)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentOutOfRangeException.ThrowIfNegative(discontinuitySequence);
        var inv = CultureInfo.InvariantCulture;
        var target = window.Segments.Count == 0 ? window.SegmentSeconds
            : Math.Max(window.SegmentSeconds, (int)Math.Round(window.Segments.Max(s => s.Duration), MidpointRounding.AwayFromZero));
        var text = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n")
            .Append(inv, $"#EXT-X-TARGETDURATION:{target}\n")
            .Append(inv, $"#EXT-X-MEDIA-SEQUENCE:{window.FirstSequence ?? 0}\n");
        if (discontinuitySequence > 0)
            text.Append(inv, $"#EXT-X-DISCONTINUITY-SEQUENCE:{discontinuitySequence}\n");
        string? init = null;
        foreach (var segment in window.Segments)
        {
            if (init is not null && !string.Equals(init, segment.InitHash, StringComparison.Ordinal))
                text.Append("#EXT-X-DISCONTINUITY\n");
            if (!string.Equals(init, segment.InitHash, StringComparison.Ordinal))
                text.Append(inv, $"#EXT-X-MAP:URI=\"{InitUri(segment.InitHash)}\"\n");
            init = segment.InitHash;
            text.Append(inv, $"#EXT-X-PROGRAM-DATE-TIME:{DateTime(segment.Start)}\n")
                .Append(inv, $"#EXTINF:{segment.Duration.ToString("0.000", inv)},\n")
                .Append(SegmentUri(segment.Sequence)).Append('\n');
        }
        return text.ToString();
    }

    private static string DateTime(DateTimeOffset time)
    {
        var ticks = (time.UtcTicks + (TimeSpan.TicksPerMillisecond / 2)) / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond;
        return new DateTimeOffset(ticks, TimeSpan.Zero).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }
}
