using System.Globalization;
using System.Text;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>Ein einzubrennender Untertitel: Bild (PGS, VobSub) per Overlay oder Text per <c>subtitles</c>-Filter (libass).</summary>
/// <param name="Image">Bild-Untertitel (Overlay), sonst Text.</param>
/// <param name="ExternalPath">Externe Datei, sonst eingebettet in der Quelle.</param>
/// <param name="StreamIndex">
/// Eingebettet: absoluter Stream-Index (Overlay) bzw. Index unter den Untertiteln (<c>si</c>). Extern als Bild: Spur in der
/// Datei (<c>MediaStream.ExternalStreamIndex</c>, eine <c>.idx</c> mit mehreren Sprachen), sonst 0.
/// </param>
/// <param name="Concat">
/// <paramref name="ExternalPath"/> ist eine ffconcat-Liste der externen Bild-Untertitel aller Teile (D88 Nachzug), mit
/// denselben Längen wie die Liste der Teile.
/// </param>
public sealed record BurnSubtitle(bool Image, string? ExternalPath, int StreamIndex, bool Concat = false);

/// <summary>
/// Ein FFmpeg-Lauf einer Session ab einem Segment (<see cref="HlsCommand.Build"/>). <see cref="ConcatInput"/>:
/// <see cref="SourcePath"/> ist eine Liste für den Concat-Demuxer (<see cref="ConcatList"/>, D88). <see cref="FrameSize"/>:
/// feste Ausgabegröße bei Teilen mit unterschiedlichem Video (D88 Nachzug), der Encoder verträgt keinen Größenwechsel.
/// <see cref="AudioSampleRate"/>: feste Abtastrate beim Neukodieren, wenn das Audio der Teile abweicht (D88 Nachzug 2,
/// die Kanäle stehen schon in <see cref="PlaybackDecision.AudioChannels"/>). <see cref="HardwareDecode"/>: Dekodieren per NVDEC
/// (<c>-hwaccel cuda</c>, nur mit NVENC), die Bilder kommen zurück in den Speicher, die Filter bleiben auf der CPU (PLAYBACK
/// „Transcode-Start mit NVENC“).
/// </summary>
public sealed record HlsJob(
    string SourcePath,
    string Folder,
    HlsPlan Plan,
    int StartSegment,
    PlaybackDecision Decision,
    int? VideoIndex,
    int? AudioIndex,
    string VideoEncoder,
    BurnSubtitle? Burn = null,
    bool SourceHdr = false,
    int? SourceHeight = null,
    string? VaapiDevice = null,
    IReadOnlySet<string>? Filters = null,
    int? Threads = null,
    double ReadRate = HlsCommand.DefaultReadRate,
    int SegmentsAhead = 5,
    bool ConcatInput = false,
    (int Width, int Height)? FrameSize = null,
    int? AudioSampleRate = null,
    bool HardwareDecode = false);

/// <summary>
/// Kommandozeile für FFmpeg nach HLS-fMP4 (PLAYBACK „Transcoding“, Entscheidung H-5 in <see cref="HlsPlan"/>). Immer
/// <c>-copyts</c> mit festem Versatz <see cref="TimestampOffset"/> und <see cref="SegmentOptions"/>: Jedes Fragment trägt
/// die Zeit der Quelle, Fragmente verschiedener Läufe passen aneinander (ohne den Versatz verschiebt der mp4-Muxer
/// bei B-Frames nur den Lauf ab 0). <c>-readrate</c> mit Anfangs-Burst von <c>SegmentsAhead</c> Segmenten begrenzt das
/// Schreiben nach einem Start, die Drossel (<c>SIGSTOP</c>) hält den Vorlauf. Keine URLs auf der Kommandozeile (N-5).
/// </summary>
public static class HlsCommand
{
    /// <summary>Lesen mit höchstens diesem Vielfachen der Echtzeit nach dem Anfangs-Burst.</summary>
    public const double DefaultReadRate = 2;

    /// <summary>Konstanter Versatz aller Zeitstempel in Sekunden, damit DTS nie negativ werden.</summary>
    public const double TimestampOffset = 1;

    public const string InitFile = "init.mp4";

    /// <summary>So viele Sekunden vor dem Ziel beginnt ein externes Bild-Untertitel beim Neustart (länger steht keiner).</summary>
    public const double SubtitleLeadSeconds = 30;

    /// <summary>
    /// Options of the mp4 muxer behind hls (hlsenc adds <c>+frag_custom+dash+delay_moov</c>). <c>skip_sidx</c>: with
    /// <c>dash</c> and a sidx, movenc sets the PTS of each fragment's first sample to the end of the previous fragment
    /// (FFmpeg 8/9 <c>mov_write_packet</c>); with an open GOP that is a leading picture's time, the keyframe's own time
    /// vanished (measured 2026-11-30). No edit list: it holds the CTS of a run's first packet, which differs between a
    /// start at 0 and a restart at an open-GOP keyframe, so fragments of two runs no longer fit one <c>init.mp4</c>;
    /// <c>avoid_negative_ts=disabled</c> keeps movenc from then shifting to 0 (<see cref="TimestampOffset"/> keeps DTS positive).
    /// </summary>
    public const string SegmentOptions = "movflags=+frag_discont+skip_sidx:use_editlist=0:avoid_negative_ts=disabled";

    /// <summary>
    /// Audio bitstream filter that drops packets before source time 0: the AAC priming packet (1024 samples) of a source
    /// or of the AAC encoder. Without an edit list (<see cref="SegmentOptions"/>) it was buffered 21 ms before the first
    /// picture, a start gap hls.js skips by a seek that WebKit sometimes never completes (measured 2026-12-15). An output
    /// <c>-ss 0</c> would also drop the first video GOP of B-frame sources (negative DTS); restart runs stay byte-identical.
    /// </summary>
    public const string DropPrimingFilter = "noise=drop=lt(pts\\,0)";

    /// <summary>Dateiname eines Fragments.</summary>
    public static string FragmentFile(int fragment) => $"f{fragment.ToString("D6", CultureInfo.InvariantCulture)}.m4s";

    /// <summary>
    /// First fragment the run writes (<c>-start_number</c>). A copy run that starts inside the file begins one fragment
    /// before its start segment (pre-roll); that fragment may carry a wrong presentation time and is never served
    /// (<see cref="TranscodeManager"/>). Transcode decodes exactly from <c>-ss</c> and needs no pre-roll.
    /// </summary>
    public static int FirstWrittenFragment(HlsJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var first = job.Plan.Segments[job.StartSegment].FirstFragment;
        // Matroska stores no DTS: after a seek libavformat guesses it for the first reordered packets, fftools then
        // shifts the PTS of one leading picture in the run's first fragment (measured 2026-11-30, HEVC 12.917 -> 12.958).
        return job.Plan.VideoCopy && job.VideoEncoder == "copy" && first > 0 ? first - 1 : first;
    }

    public static IReadOnlyList<string> Build(HlsJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var inv = CultureInfo.InvariantCulture;
        var plan = job.Plan;
        var transcode = job.VideoEncoder != "copy";
        var family = transcode ? HardwareKinds.FamilyOf(job.VideoEncoder) : HardwareKinds.None;
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" };
        if (job.Threads is { } threads)
            args.AddRange(["-threads", threads.ToString(inv)]);
        if (family == HardwareKinds.Vaapi)
            args.AddRange(["-vaapi_device", job.VaapiDevice ?? "/dev/dri/renderD128"]);
        else if (family == HardwareKinds.Qsv)
            args.AddRange(["-init_hw_device", $"vaapi=va:{job.VaapiDevice ?? "/dev/dri/renderD128"}", "-init_hw_device", "qsv=qs@va", "-filter_hw_device", "qs"]);
        // Nur für die Quelle (Eingabe-Option vor dem ersten -i). Ohne -hwaccel_output_format landen die Bilder wieder im
        // Speicher; kann NVDEC das Profil nicht (z. B. H.264 High 10), dekodiert FFmpeg selbst weiter (gemessen 2026-11-24).
        if (job.HardwareDecode && family == HardwareKinds.Nvenc)
            args.AddRange(["-hwaccel", "cuda"]);

        args.Add("-copyts");
        var firstFragment = FirstWrittenFragment(job);
        var seek = plan.FragmentStart(firstFragment) - plan.StartTime;
        var inputSeek = seek;
        // Copy seeks halfway to the next keyframe: concat (D88) and B-frame sources without PTS seek land one keyframe early
        // (measured: concat -ss 12 -> 10, Matroska -ss 20.02 -> 18.018); transcode decodes from -ss exactly.
        if (!transcode && seek > 0)
        {
            var next = firstFragment + 1 < plan.FragmentCount ? plan.FragmentStart(firstFragment + 1) : plan.StartTime + plan.Duration;
            inputSeek = seek + ((next - plan.FragmentStart(firstFragment)) / 2);
        }
        if (inputSeek > 0)
            args.AddRange(["-ss", inputSeek.ToString("0.######", inv)]);
        var burst = job.SegmentsAhead * HlsPlan.SegmentSeconds;
        args.AddRange(["-readrate", job.ReadRate.ToString("0.##", inv), "-readrate_initial_burst", burst.ToString("0.##", inv)]);
        // Mehrteilige Version (D88): SourcePath ist eine ffconcat-Liste mit absoluten Pfaden, deshalb -safe 0.
        if (job.ConcatInput)
            args.AddRange(["-f", "concat", "-safe", "0"]);
        args.AddRange(["-i", job.SourcePath]);
        var external = job.Burn is { ExternalPath: { } path, Image: true } ? path : null;
        if (external is not null)
        {
            // Früher als das Video (gemessen): Ein Seek genau auf den Zielpunkt überspringt den Untertitel, der dort schon
            // läuft, er fehlte bis zum nächsten. Das Overlay verwirft die früheren Bilder (-copyts, gleiche Zeitachse).
            var subtitleSeek = seek - SubtitleLeadSeconds;
            if (subtitleSeek > 0)
                args.AddRange(["-ss", subtitleSeek.ToString("0.######", inv)]);
            if (job.Burn!.Concat)
                args.AddRange(["-f", "concat", "-safe", "0"]);
            args.AddRange(["-i", external]);
        }

        if (job.VideoIndex is { } video)
        {
            var filter = transcode ? VideoFilter(job, video) : null;
            if (filter is not null)
                args.AddRange(["-filter_complex", filter, "-map", "[v]"]);
            else
                args.AddRange(["-map", $"0:{video.ToString(inv)}"]);
        }
        if (job.AudioIndex is { } audio)
            args.AddRange(["-map", $"0:{audio.ToString(inv)}"]);
        args.AddRange(["-sn", "-dn", "-map_metadata", "-1", "-map_chapters", "-1"]);

        if (job.VideoIndex is not null)
        {
            if (transcode)
                args.AddRange(VideoEncoding(job, plan, job.StartSegment));
            else
                args.AddRange(["-c:v", "copy"]);
            if (job.Decision.VideoCodec == VideoCodecs.Hevc)
                args.AddRange(["-tag:v", "hvc1"]);
        }
        if (job.AudioIndex is not null)
        {
            args.AddRange(AudioEncoding(job.Decision, job.AudioSampleRate));
            args.AddRange(["-bsf:a", DropPrimingFilter]);
        }

        args.AddRange(["-output_ts_offset", TimestampOffset.ToString("0.###", inv), "-max_muxing_queue_size", "2048",
            "-f", "hls", "-hls_time", job.VideoIndex is null ? HlsPlan.SegmentSeconds.ToString(inv) : "0",
            "-hls_list_size", "0", "-hls_segment_type", "fmp4", "-hls_fmp4_init_filename", InitFile,
            "-hls_segment_options", SegmentOptions, "-hls_flags", "temp_file",
            "-start_number", firstFragment.ToString(inv),
            "-hls_segment_filename", Path.Combine(job.Folder, "f%06d.m4s"),
            Path.Combine(job.Folder, "ffmpeg.m3u8")]);
        return args;
    }

    /// <summary>
    /// Filterkette für Transcode: Skalieren, Tonemapping, Einbrennen, Format; <c>null</c> = keine nötig. Skaliert wird zuerst,
    /// damit Tonemapping und Untertitel nur noch die Zielgröße rechnen (4K HDR → 1080p: ein Drittel schneller, PLAYBACK
    /// „Transcode-Start mit NVENC“). Bild-Untertitel liegen davor auf der Quelle (Overlay in Quellgröße).
    /// </summary>
    private static string? VideoFilter(HlsJob job, int video)
    {
        var inv = CultureInfo.InvariantCulture;
        var filters = job.Filters ?? new HashSet<string>();
        var chain = new List<string>();
        var cap = MaxQualities.Height(job.Decision.Resolution);
        if (job.FrameSize is { Width: > 0, Height: > 0 } frame)
        {
            // Teile mit anderer Größe (D88 Nachzug): alle auf die Größe von Teil 1 (gedeckelt), Seitenverhältnis mit Rand.
            var (w, h) = cap is { } c && frame.Height > c ? (Even((double)frame.Width * c / frame.Height), Even(c)) : (Even(frame.Width), Even(frame.Height));
            var size = $"{w.ToString(inv)}:{h.ToString(inv)}";
            chain.Add($"scale={size}:force_original_aspect_ratio=decrease,pad={size}:-1:-1,setsar=1");
        }
        else if (cap is { } height && (job.SourceHeight is null || job.SourceHeight > height))
        {
            chain.Add($"scale=-2:{height.ToString(inv)}");
        }
        if (job.SourceHdr && job.Decision.VideoRange == VideoRanges.Sdr)
        {
            if (filters.Contains("tonemapx"))
                chain.Add("tonemapx=tonemap=bt2390:transfer=bt709:matrix=bt709:primaries=bt709:range=tv:format=yuv420p");
            else if (filters.Contains("zscale") && filters.Contains("tonemap"))
                chain.Add("zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv");
        }
        if (job.Burn is { Image: false } text)
        {
            var file = text.ExternalPath ?? job.SourcePath;
            var subtitle = $"subtitles=filename={Escape(file)}";
            if (text.ExternalPath is null)
                subtitle += $":si={text.StreamIndex.ToString(inv)}";
            chain.Add(subtitle);
        }
        var family = HardwareKinds.FamilyOf(job.VideoEncoder);
        chain.Add(family is HardwareKinds.Vaapi or HardwareKinds.Qsv ? "format=nv12" : "format=yuv420p");
        if (family == HardwareKinds.Vaapi)
            chain.Add("hwupload");
        else if (family == HardwareKinds.Qsv)
            chain.Add("hwupload=extra_hw_frames=64");

        var source = $"[0:{video.ToString(inv)}]";
        if (job.Burn is { Image: true } image)
        {
            var overlay = image.ExternalPath is not null ? $"[1:{image.StreamIndex.ToString(inv)}]" : $"[0:{image.StreamIndex.ToString(inv)}]";
            return $"{source}{overlay}overlay=eof_action=pass,{string.Join(',', chain)}[v]";
        }
        return $"{source}{string.Join(',', chain)}[v]";
    }

    /// <summary>Gerade Pixelzahl (yuv420p), mindestens 2.</summary>
    private static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2, MidpointRounding.AwayFromZero) * 2);

    private static IEnumerable<string> VideoEncoding(HlsJob job, HlsPlan plan, int startSegment)
    {
        var encoder = job.VideoEncoder;
        var args = new List<string> { "-c:v", encoder };
        var bitrate = job.Decision.MaxBitrate is > 0 and var total ? Math.Max(300_000, total - AudioBitrate(job.Decision)) : (long?)null;
        switch (HardwareKinds.FamilyOf(encoder))
        {
            case HardwareKinds.Nvenc:
                args.AddRange(["-preset", "p4", "-forced-idr", "1", "-no-scenecut", "1", "-g", "999999"]);
                args.AddRange(bitrate is { } b ? ["-rc", "vbr", "-b:v", Bits(b), "-maxrate", Bits(b), "-bufsize", Bits(b * 2)] : ["-rc", "vbr", "-cq", "23"]);
                break;
            case HardwareKinds.Vaapi:
                args.AddRange(["-g", "999999"]);
                args.AddRange(bitrate is { } v ? ["-b:v", Bits(v), "-maxrate", Bits(v)] : ["-qp", "23"]);
                break;
            case HardwareKinds.Qsv:
                args.AddRange(["-preset", "veryfast", "-g", "999999"]);
                args.AddRange(bitrate is { } q ? ["-b:v", Bits(q), "-maxrate", Bits(q)] : ["-global_quality", "23"]);
                break;
            default:
                args.AddRange(["-preset", "veryfast", "-g", "999999", "-keyint_min", "1", "-sc_threshold", "0"]);
                if (encoder == "libx264")
                    args.AddRange(["-profile:v", "high"]);
                else
                    args.AddRange(["-x265-params", "scenecut=0:open-gop=0"]);
                args.AddRange(bitrate is { } s ? ["-b:v", Bits(s), "-maxrate", Bits(s), "-bufsize", Bits(s * 2)] : ["-crf", "23"]);
                break;
        }
        // Keyframes genau an den Segmentgrenzen (absolute Zeit wegen -copyts), sonst keine (H-5).
        args.AddRange(["-force_key_frames", plan.ForcedKeyframes(startSegment)]);
        return args;
    }

    private static IEnumerable<string> AudioEncoding(PlaybackDecision decision, int? sampleRate)
    {
        if (decision.AudioCopy)
            return ["-c:a", "copy"];
        var encoder = decision.AudioCodec switch
        {
            AudioCodecs.Ac3 => "ac3",
            AudioCodecs.Eac3 => "eac3",
            AudioCodecs.Opus => "libopus",
            AudioCodecs.Mp3 => "libmp3lame",
            AudioCodecs.Flac => "flac",
            _ => "aac",
        };
        var args = new List<string> { "-c:a", encoder, "-b:a", Bits(AudioBitrate(decision)) };
        if (DownmixFilter.Applies(decision.AudioChannels))
            args.AddRange(["-af", DownmixFilter.Stereo]);
        else if (decision.AudioChannels is { } channels)
            args.AddRange(["-ac", channels.ToString(CultureInfo.InvariantCulture)]);
        if (sampleRate is > 0 and var rate)
            args.AddRange(["-ar", rate.ToString(CultureInfo.InvariantCulture)]);
        return args;
    }

    private static long AudioBitrate(PlaybackDecision decision) => decision.AudioCopy ? 0 : (decision.AudioChannels ?? 2) > 2 ? 384_000 : 192_000;

    private static string Bits(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Wert einer Filteroption mit beiden Ebenen der FFmpeg-Maskierung: erst für die Optionen des Filters
    /// (<c>\ ' :</c>), dann für den Filtergraphen (<c>\ ' [ ] , ;</c>). Ohne Shell, die Argumente gehen einzeln an FFmpeg.
    /// </summary>
    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var option = new StringBuilder();
        foreach (var c in value)
        {
            if (c is '\\' or '\'' or ':')
                option.Append('\\');
            option.Append(c);
        }
        var graph = new StringBuilder();
        foreach (var c in option.ToString())
        {
            if (c is '\\' or '\'' or '[' or ']' or ',' or ';')
                graph.Append('\\');
            graph.Append(c);
        }
        return graph.ToString();
    }
}

/// <summary>Liste für den Concat-Demuxer von FFmpeg (<c>ffconcat version 1.0</c>, D88).</summary>
public static class ConcatList
{
    public const string FileName = "parts.ffconcat";

    /// <summary>Liste der externen Bild-Untertitel je Teil (D88 Nachzug).</summary>
    public const string SubtitleFileName = "subtitles.ffconcat";

    /// <summary>
    /// Je Teil <c>file</c> (in einfachen Anführungszeichen, <c>'</c> als <c>'\''</c>) und <c>duration</c>: Die Längen legen die
    /// Versätze der Teile fest, dieselben wie in <see cref="KeyframeList.Concat"/>. Mit <paramref name="inpoints"/> je Teil
    /// <c>inpoint</c>: Ohne zieht der Demuxer die eigene Startzeit der Datei ab, bei einer Untertitel-Datei ist das der erste
    /// Untertitel (gemessen: alle um diesen Wert zu früh). Für Untertitel deshalb die Startzeit des Video-Teils (D88 Nachzug).
    /// Ein Eintrag <c>null</c> lässt <c>inpoint</c> weg: Eine VobSub-<c>.idx</c> beginnt schon bei 0, ein <c>inpoint</c> vor
    /// ihrem ersten Untertitel bricht das Öffnen ab („Result too large“, gemessen, D88 Nachzug 2).
    /// </summary>
    public static string Build(IReadOnlyList<(string Path, double Duration)> parts, IReadOnlyList<double?>? inpoints = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (inpoints is not null && inpoints.Count != parts.Count)
            throw new ArgumentException("One inpoint per part.", nameof(inpoints));
        var inv = CultureInfo.InvariantCulture;
        var builder = new StringBuilder("ffconcat version 1.0\n");
        for (var i = 0; i < parts.Count; i++)
        {
            var (path, duration) = parts[i];
            builder.Append("file '").Append(path.Replace("'", "'\\''", StringComparison.Ordinal)).Append("'\n");
            if (inpoints?[i] is { } inpoint)
                builder.Append(inv, $"inpoint {inpoint:0.######}\n");
            builder.Append(inv, $"duration {duration:0.######}\n");
        }
        return builder.ToString();
    }
}
