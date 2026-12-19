using System.Globalization;
using System.Text;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// Ein Segment der VOD-Playlist. <see cref="Start"/> in Sekunden der Quelle (absolut, wie ffprobe <c>pts_time</c>),
/// <see cref="FirstFragment"/> bis <see cref="LastFragment"/> sind die FFmpeg-Fragmente, aus denen es besteht.
/// </summary>
public sealed record HlsSegment(int Index, double Start, double Duration, int FirstFragment, int LastFragment);

/// <summary>
/// Segmentgrenzen einer Session (H-5, Entscheidung m3-transcode). FFmpeg schneidet bei <c>-hls_time 0</c> an
/// <b>jedem</b> Keyframe ein Fragment (<c>f{n}.m4s</c>, <c>n</c> über <c>-start_number</c>):
/// <list type="bullet">
/// <item><b>Remux</b> (Video kopiert): Fragment <c>n</c> = Keyframe <c>n</c> der Quelle (ffprobe, <see cref="KeyframeIndex"/>).
/// Segmentgrenze = erster Keyframe ≥ vorige Grenze + <see cref="SegmentSeconds"/>, ein Segment ist die Verkettung seiner
/// Fragmente (mehrere <c>moof</c>/<c>mdat</c> in einem fMP4-Segment sind zulässig). Bei 2-s-GOP 6 s, bei 10-s-GOP 10 s.</item>
/// <item><b>Transcode</b>: Grenzen fest alle <see cref="SegmentSeconds"/>, der Encoder setzt genau dort Keyframes
/// (<c>-force_key_frames</c>, sonst keine), ein Fragment je Segment.</item>
/// </list>
/// Ein Neustart (Seek, Leerlauf, Platz) beginnt immer an einer Segmentgrenze, deshalb passen die Fragmente aller Läufe
/// lückenlos aneinander, und die Playlist steht vorab fest.
/// </summary>
public sealed class HlsPlan
{
    /// <summary>Ziel-Segmentlänge (PLAYBACK „Transcoding“).</summary>
    public const double SegmentSeconds = 6;

    /// <summary>Toleranz beim Vergleich von Zeitstempeln (Matroska rundet auf Millisekunden).</summary>
    private const double Epsilon = 0.01;

    private readonly double[] _fragmentStarts;

    private HlsPlan(IReadOnlyList<HlsSegment> segments, double[] fragmentStarts, double startTime, double duration, bool copy)
    {
        Segments = segments;
        _fragmentStarts = fragmentStarts;
        StartTime = startTime;
        Duration = duration;
        VideoCopy = copy;
    }

    public IReadOnlyList<HlsSegment> Segments { get; }

    /// <summary>Startzeit der Quelle (ffprobe <c>format.start_time</c>), Bezug für <c>-ss</c>.</summary>
    public double StartTime { get; }

    public double Duration { get; }

    /// <summary>Fragmente = Keyframes der Quelle (Remux) statt Segmente (Transcode).</summary>
    public bool VideoCopy { get; }

    public int FragmentCount => _fragmentStarts.Length;

    /// <summary>Remux: Segmente aus der Keyframe-Liste. Ohne Keyframes (kein Video) wie Transcode.</summary>
    public static HlsPlan ForCopy(KeyframeList keyframes)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        var frames = keyframes.Keyframes.Where(k => k >= keyframes.StartTime - Epsilon && k < keyframes.End - Epsilon).Distinct().Order().ToArray();
        if (frames.Length == 0)
            return ForTranscode(keyframes.StartTime, keyframes.Duration);

        var segments = new List<HlsSegment>();
        var first = 0;
        for (var k = 1; k <= frames.Length; k++)
        {
            var isBoundary = k == frames.Length || frames[k] >= frames[first] + SegmentSeconds - Epsilon;
            if (!isBoundary)
                continue;
            var end = k == frames.Length ? keyframes.End : frames[k];
            segments.Add(new HlsSegment(segments.Count, frames[first], end - frames[first], first, k - 1));
            first = k;
        }
        return new HlsPlan(segments, frames, keyframes.StartTime, keyframes.Duration, copy: true);
    }

    /// <summary>Transcode: feste Grenzen alle <see cref="SegmentSeconds"/> ab <paramref name="startTime"/>.</summary>
    public static HlsPlan ForTranscode(double startTime, double duration)
    {
        if (duration <= 0)
            duration = SegmentSeconds;
        var count = Math.Max(1, (int)Math.Ceiling((duration - Epsilon) / SegmentSeconds));
        var segments = new HlsSegment[count];
        var starts = new double[count];
        for (var i = 0; i < count; i++)
        {
            var start = startTime + (i * SegmentSeconds);
            starts[i] = start;
            segments[i] = new HlsSegment(i, start, Math.Min(SegmentSeconds, startTime + duration - start), i, i);
        }
        return new HlsPlan(segments, starts, startTime, duration, copy: false);
    }

    /// <summary>Startzeit eines Fragments (absolut).</summary>
    public double FragmentStart(int fragment) => _fragmentStarts[fragment];

    /// <summary>Segment, in das die Position <paramref name="seconds"/> (relativ zum Anfang) fällt.</summary>
    public int SegmentAt(double seconds)
    {
        var absolute = StartTime + Math.Max(0, seconds);
        var low = 0;
        var high = Segments.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (Segments[mid].Start <= absolute + Epsilon)
                low = mid;
            else
                high = mid - 1;
        }
        return low;
    }

    /// <summary>Segment eines Fragments.</summary>
    public int SegmentOfFragment(int fragment)
    {
        var low = 0;
        var high = Segments.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (Segments[mid].FirstFragment <= fragment)
                low = mid;
            else
                high = mid - 1;
        }
        return low;
    }

    /// <summary>
    /// Kommaliste der Keyframe-Zeitpunkte für <c>-force_key_frames</c> ab Segment <paramref name="fromSegment"/>
    /// (absolute Zeit, FFmpeg läuft mit <c>-copyts</c>). Nur für Transcode.
    /// </summary>
    public string ForcedKeyframes(int fromSegment)
    {
        var builder = new StringBuilder();
        for (var i = fromSegment; i < Segments.Count; i++)
        {
            if (builder.Length > 0)
                builder.Append(',');
            builder.Append(Segments[i].Start.ToString("0.###", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }

    /// <summary>VOD-Medien-Playlist mit allen Segmenten (sie entstehen beim Abruf), Segmente <c>{n}.m4s</c>, Init <c>init.mp4</c>.</summary>
    public string MediaPlaylist()
    {
        var inv = CultureInfo.InvariantCulture;
        var target = (int)Math.Ceiling(Segments.Max(s => s.Duration) - Epsilon);
        var builder = new StringBuilder()
            .Append("#EXTM3U\n#EXT-X-VERSION:7\n")
            .Append(inv, $"#EXT-X-TARGETDURATION:{Math.Max(1, target)}\n")
            .Append("#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-INDEPENDENT-SEGMENTS\n")
            .Append("#EXT-X-MAP:URI=\"init.mp4\"\n");
        foreach (var segment in Segments)
            builder.Append(inv, $"#EXTINF:{segment.Duration:0.000000},\n{segment.Index}.m4s\n");
        return builder.Append("#EXT-X-ENDLIST\n").ToString();
    }
}

/// <summary>Keyframes (absolute Sekunden) einer Datei samt Startzeit und Länge (ffprobe).</summary>
public sealed record KeyframeList(double StartTime, double Duration, IReadOnlyList<double> Keyframes)
{
    public double End => StartTime + Duration;

    /// <summary>
    /// Zeitachse des Concat-Demuxers über mehrere Teile (D88): Teil k beginnt bei der Summe der Längen davor, seine
    /// Zeitstempel verlieren die eigene Startzeit (FFmpeg <c>concatdec</c> rechnet <c>ts − start_time + Versatz</c>, die
    /// Längen gibt die Liste per <c>duration</c> vor). Startzeit des Ergebnisses 0.
    /// </summary>
    public static KeyframeList Concat(IReadOnlyList<KeyframeList> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var frames = new List<double>();
        var offset = 0d;
        foreach (var part in parts)
        {
            foreach (var keyframe in part.Keyframes)
            {
                var at = keyframe - part.StartTime + offset;
                if (frames.Count == 0 || at > frames[^1])
                    frames.Add(at);
            }
            offset += part.Duration;
        }
        return new KeyframeList(0, offset, frames);
    }
}
