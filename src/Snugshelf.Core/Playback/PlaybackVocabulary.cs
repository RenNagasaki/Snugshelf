using System.Collections.Frozen;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Playback;

/// <summary>
/// Container, wie sie Geräteprofil und Entscheidung nennen (D81, B-7). <c>MediaVersion.Container</c> ist die
/// Dateiendung aus dem Scan, <see cref="MediaCodecNames.FromProbe"/> bildet sie hierauf ab.
/// </summary>
public static class MediaContainers
{
    public const string Mp4 = "mp4";
    public const string Mkv = "mkv";
    public const string Webm = "webm";
    public const string MpegTs = "ts";
    public const string Avi = "avi";

    /// <summary>HLS mit fMP4-Segmenten, das Ziel von Remux und Transcode.</summary>
    public const string HlsFmp4 = "hls-fmp4";

    public static IReadOnlySet<string> All { get; } = new[] { Mp4, Mkv, Webm, MpegTs, Avi, HlsFmp4 }.ToFrozenSet(StringComparer.Ordinal);
}

/// <summary>Video-Codecs des Vokabulars (D81).</summary>
public static class VideoCodecs
{
    public const string H264 = "h264";
    public const string Hevc = "hevc";
    public const string Av1 = "av1";
    public const string Vp9 = "vp9";
    public const string Mpeg2 = "mpeg2";
    public const string Mpeg4 = "mpeg4";
    public const string Vc1 = "vc1";

    public static IReadOnlySet<string> All { get; } = new[] { H264, Hevc, Av1, Vp9, Mpeg2, Mpeg4, Vc1 }.ToFrozenSet(StringComparer.Ordinal);
}

/// <summary>
/// Profile einer Videospur in der Schreibweise von ffprobe (<c>MediaStream.Profile</c>) für <c>VideoCodecProfile.Profiles</c>
/// (M3 Nachzug, D87). <see cref="Known"/> = was ein Geräteprofil nennen darf, <see cref="Default"/> und
/// <see cref="DefaultMaxBitDepth"/> = was gilt, wenn das Gerät nichts nennt (breit dekodierbar: H.264 nur 8 Bit,
/// HEVC Main/Main 10, AV1 Main, VP9 Profile 0/2). Nur Codecs mit Einträgen werden geprüft.
/// </summary>
public static class VideoProfiles
{
    public const int MinBitDepth = 8;

    public const int MaxBitDepth = 16;

    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Known { get; } = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        [VideoCodecs.H264] = Set("Baseline", "Constrained Baseline", "Main", "Extended", "High", "Progressive High", "Constrained High",
            "High 10", "High 10 Intra", "High 4:2:2", "High 4:2:2 Intra", "High 4:4:4", "High 4:4:4 Predictive", "High 4:4:4 Intra", "CAVLC 4:4:4"),
        [VideoCodecs.Hevc] = Set("Main", "Main 10", "Main Still Picture", "Rext", "SCC"),
        [VideoCodecs.Av1] = Set("Main", "High", "Professional"),
        [VideoCodecs.Vp9] = Set("Profile 0", "Profile 1", "Profile 2", "Profile 3"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Default { get; } = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        [VideoCodecs.H264] = Set("Baseline", "Constrained Baseline", "Main", "High", "Progressive High", "Constrained High"),
        [VideoCodecs.Hevc] = Set("Main", "Main 10", "Main Still Picture"),
        [VideoCodecs.Av1] = Set("Main"),
        [VideoCodecs.Vp9] = Set("Profile 0", "Profile 2"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static IReadOnlyDictionary<string, int> DefaultMaxBitDepth { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [VideoCodecs.H264] = 8,
        [VideoCodecs.Hevc] = 10,
        [VideoCodecs.Av1] = 10,
        [VideoCodecs.Vp9] = 10,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Profil bekannt für den Codec? Codecs ohne Liste nehmen keine Profile an.</summary>
    public static bool IsKnown(string codec, string profile) => Known.TryGetValue(codec, out var known) && known.Contains(profile);

    private static FrozenSet<string> Set(params string[] values) => values.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Audio-Codecs des Vokabulars (D81).</summary>
public static class AudioCodecs
{
    public const string Aac = "aac";
    public const string Ac3 = "ac3";
    public const string Eac3 = "eac3";
    public const string TrueHd = "truehd";
    public const string Dts = "dts";
    public const string Opus = "opus";
    public const string Flac = "flac";
    public const string Mp3 = "mp3";
    public const string Vorbis = "vorbis";
    public const string Pcm = "pcm";

    public static IReadOnlySet<string> All { get; } = new[] { Aac, Ac3, Eac3, TrueHd, Dts, Opus, Flac, Mp3, Vorbis, Pcm }.ToFrozenSet(StringComparer.Ordinal);
}

/// <summary>Untertitel-Formate (D81). Text-Formate gehen als WebVTT an den Client, Bild-Formate werden eingebrannt.</summary>
public static class SubtitleFormats
{
    public const string Srt = "srt";
    public const string Ass = "ass";
    public const string WebVtt = "webvtt";
    public const string MovText = "mov_text";
    public const string Pgs = "pgs";
    public const string VobSub = "vobsub";
    public const string DvbSub = "dvbsub";
    public const string MicroDvd = "microdvd";
    public const string SubViewer = "subviewer";

    public static IReadOnlySet<string> All { get; } = new[] { Srt, Ass, WebVtt, MovText, Pgs, VobSub, DvbSub, MicroDvd, SubViewer }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Bild-Untertitel: nur per Einbrennen (Transcode).</summary>
    public static IReadOnlySet<string> Image { get; } = new[] { Pgs, VobSub, DvbSub }.ToFrozenSet(StringComparer.Ordinal);

    public static bool IsImage(string? format) => format is not null && Image.Contains(format);
}

/// <summary>
/// Codec-Namen externer Untertitel wie ffprobe sie nennt (<c>MediaStream.Codec</c>), soweit der Code sie selbst setzt oder
/// auswertet. Eine <c>.sub</c> ohne <c>.idx</c> ist je nach Inhalt VobSub oder Text (D89).
/// </summary>
public static class SubtitleCodecs
{
    public const string DvdSubtitle = "dvd_subtitle";
    public const string MicroDvd = "microdvd";
    public const string SubViewer = "subviewer";

    /// <summary>
    /// FFmpeg-Demuxer, den die Umwandlung einer externen Datei mit diesem Codec erzwingen muss (<c>-f</c>), sonst
    /// <c>null</c>: Die Erkennung von FFmpeg verlangt bei MicroDVD drei passende Zeilen, kurze Dateien öffnen sonst nicht.
    /// </summary>
    public static string? ForcedDemuxer(string? codec) => codec switch
    {
        MicroDvd => MicroDvd,
        SubViewer => SubViewer,
        _ => null,
    };
}

/// <summary>
/// Abbildung der Namen aus dem Scan (ffprobe <c>codec_name</c>, Dateiendung) auf das Vokabular (D81, Tabelle
/// <c>tests/fixtures/playback/codecs.tsv</c>). Unbekannte Namen bleiben <c>null</c>: Der Decider behandelt sie als
/// nicht abspielbar und transkodiert.
/// </summary>
public static class MediaCodecNames
{
    private static readonly FrozenDictionary<string, string> Containers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["mp4"] = MediaContainers.Mp4,
        ["m4v"] = MediaContainers.Mp4,
        ["mov"] = MediaContainers.Mp4,
        ["mkv"] = MediaContainers.Mkv,
        ["webm"] = MediaContainers.Webm,
        ["ts"] = MediaContainers.MpegTs,
        ["m2ts"] = MediaContainers.MpegTs,
        ["mts"] = MediaContainers.MpegTs,
        ["avi"] = MediaContainers.Avi,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> Video = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["h264"] = VideoCodecs.H264,
        ["hevc"] = VideoCodecs.Hevc,
        ["h265"] = VideoCodecs.Hevc,
        ["av1"] = VideoCodecs.Av1,
        ["vp9"] = VideoCodecs.Vp9,
        ["mpeg2video"] = VideoCodecs.Mpeg2,
        ["mpeg4"] = VideoCodecs.Mpeg4,
        ["vc1"] = VideoCodecs.Vc1,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> Audio = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["aac"] = AudioCodecs.Aac,
        ["ac3"] = AudioCodecs.Ac3,
        ["eac3"] = AudioCodecs.Eac3,
        ["truehd"] = AudioCodecs.TrueHd,
        ["dts"] = AudioCodecs.Dts,
        ["opus"] = AudioCodecs.Opus,
        ["flac"] = AudioCodecs.Flac,
        ["mp3"] = AudioCodecs.Mp3,
        ["vorbis"] = AudioCodecs.Vorbis,
        ["pcm_s16le"] = AudioCodecs.Pcm,
        ["pcm_s24le"] = AudioCodecs.Pcm,
        ["pcm_bluray"] = AudioCodecs.Pcm,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> Subtitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["subrip"] = SubtitleFormats.Srt,
        ["srt"] = SubtitleFormats.Srt,
        ["ass"] = SubtitleFormats.Ass,
        ["ssa"] = SubtitleFormats.Ass,
        ["webvtt"] = SubtitleFormats.WebVtt,
        ["mov_text"] = SubtitleFormats.MovText,
        ["hdmv_pgs_subtitle"] = SubtitleFormats.Pgs,
        ["dvd_subtitle"] = SubtitleFormats.VobSub,
        ["dvb_subtitle"] = SubtitleFormats.DvbSub,
        [SubtitleCodecs.MicroDvd] = SubtitleFormats.MicroDvd,
        [SubtitleCodecs.SubViewer] = SubtitleFormats.SubViewer,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Container aus der Dateiendung (<c>MediaVersion.Container</c>), sonst <c>null</c>.</summary>
    public static string? Container(string? extension) =>
        extension is not null && Containers.TryGetValue(extension.TrimStart('.'), out var value) ? value : null;

    /// <summary>Codec bzw. Format einer Spur aus dem ffprobe-Namen, sonst <c>null</c>.</summary>
    public static string? FromProbe(MediaStreamType type, string? codecName)
    {
        if (string.IsNullOrEmpty(codecName))
            return null;
        var table = type switch
        {
            MediaStreamType.Video => Video,
            MediaStreamType.Audio => Audio,
            _ => Subtitles,
        };
        return table.TryGetValue(codecName, out var value) ? value : null;
    }
}

/// <summary>
/// Stabile Codes der Begründungen einer Entscheidung (<c>PlaybackDecision.Reasons</c>, D81). Texte in der WebUI unter
/// <c>playback.reasons.&lt;code&gt;</c> (<c>player.json</c>), auch für die Seite „Aktivität“. Ein neuer Code braucht
/// Texte in allen Sprachen.
/// </summary>
public static class PlaybackReasons
{
    public const string ContainerUnsupported = "container_unsupported";
    public const string VideoCodecUnsupported = "video_codec_unsupported";
    public const string AudioCodecUnsupported = "audio_codec_unsupported";
    public const string AudioChannelsExceeded = "audio_channels_exceeded";
    public const string BitrateExceeded = "bitrate_exceeded";
    public const string RemoteBitrateLimit = "remote_bitrate_limit";
    public const string ResolutionExceeded = "resolution_exceeded";
    public const string MaxQuality = "max_quality";
    public const string SubtitleBurnIn = "subtitle_burn_in";
    public const string HdrTonemap = "hdr_tonemap";
    public const string UnknownCodec = "unknown_codec";

    /// <summary>Mehrteilige Version (D88): nie Direct Play, die Teile laufen verkettet über Remux oder Transcode.</summary>
    public const string MultiPart = "multi_part";

    /// <summary>
    /// Die Teile einer mehrteiligen Version haben Video mit anderer Auflösung, anderem Profil oder anderer Bittiefe
    /// (D88 Nachzug, <see cref="MediaParts.VideoDiffers"/>): Copy über den Concat-Demuxer bräche, also Transcode. Ebenso
    /// Audio mit anderer Kanalzahl oder Abtastrate (D88 Nachzug 2, <see cref="MediaParts.AudioDiffers"/>): Audio neu kodiert.
    /// </summary>
    public const string PartsDiffer = "parts_differ";

    /// <summary>
    /// The chosen audio track is not the one a browser plays from the file by itself (default disposition, otherwise the
    /// first audio track of <see cref="MediaParts.Primary"/>, D133): no direct play, remux with the chosen track.
    /// </summary>
    public const string AudioTrackNotDefault = "audio_track_not_default";

    /// <summary>
    /// The client could not decode the remux or direct-play stream and asked for a transcode (<c>fallback: decodeError</c>,
    /// D157 (10)); forced transcode of the session's version.
    /// </summary>
    public const string ClientDecodeError = "client_decode_error";

    public static IReadOnlySet<string> All { get; } = new[]
    {
        ContainerUnsupported, VideoCodecUnsupported, AudioCodecUnsupported, AudioChannelsExceeded, BitrateExceeded,
        RemoteBitrateLimit, ResolutionExceeded, MaxQuality, SubtitleBurnIn, HdrTonemap, UnknownCodec, MultiPart, PartsDiffer,
        AudioTrackNotDefault, ClientDecodeError,
    }.ToFrozenSet(StringComparer.Ordinal);
}

/// <summary>Höchste Qualität (Präferenz und Geräteprofil, D81). <c>original</c> = keine Grenze.</summary>
public static class MaxQualities
{
    public const string Original = "original";
    public const string P2160 = "2160p";
    public const string P1080 = "1080p";
    public const string P720 = "720p";
    public const string P480 = "480p";

    public static IReadOnlyList<string> All { get; } = [Original, P2160, P1080, P720, P480];

    public static bool IsValid(string? value) => value is not null && All.Contains(value, StringComparer.Ordinal);

    /// <summary>Höhe in Pixeln, <c>null</c> für <see cref="Original"/> oder unbekannt.</summary>
    public static int? Height(string? value) => value switch
    {
        P2160 => 2160,
        P1080 => 1080,
        P720 => 720,
        P480 => 480,
        _ => null,
    };
}

/// <summary>
/// Sprachen der Wiedergabe (D81): gespeichert und verglichen als ISO 639-2/B (wie ffprobe <c>MediaStream.Language</c>),
/// die einzige Abbildung auf BCP 47 (UI-Sprache der WebUI) steht hier.
/// </summary>
public static class PlaybackLanguages
{
    /// <summary>ISO 639-2/T (Terminologie) → /B (bibliographisch), nur die Sprachen mit zwei Codes.</summary>
    private static readonly FrozenDictionary<string, string> TerminologyToBibliographic = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["deu"] = "ger", ["fra"] = "fre", ["nld"] = "dut", ["ces"] = "cze", ["zho"] = "chi", ["ell"] = "gre",
        ["fas"] = "per", ["isl"] = "ice", ["mkd"] = "mac", ["mri"] = "mao", ["msa"] = "may", ["mya"] = "bur",
        ["ron"] = "rum", ["slk"] = "slo", ["sqi"] = "alb", ["hye"] = "arm", ["eus"] = "baq", ["bod"] = "tib",
        ["cym"] = "wel", ["kat"] = "geo",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> Bcp47ToBibliographic = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["de"] = "ger", ["en"] = "eng", ["fr"] = "fre", ["es"] = "spa", ["it"] = "ita", ["nl"] = "dut", ["pt"] = "por",
        ["ru"] = "rus", ["ja"] = "jpn", ["ko"] = "kor", ["zh"] = "chi", ["pl"] = "pol", ["sv"] = "swe", ["da"] = "dan",
        ["no"] = "nor", ["nb"] = "nob", ["fi"] = "fin", ["cs"] = "cze", ["tr"] = "tur", ["el"] = "gre", ["hu"] = "hun",
        ["he"] = "heb", ["ar"] = "ara", ["hi"] = "hin", ["uk"] = "ukr", ["ro"] = "rum", ["sk"] = "slo",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> BibliographicToBcp47 =
        Bcp47ToBibliographic.ToFrozenDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);

    /// <summary>
    /// Normalisiert auf ISO 639-2/B in Kleinbuchstaben (<c>deu</c> → <c>ger</c>). Ein BCP-47-Code (<c>de</c>, <c>de-AT</c>)
    /// wird ebenfalls abgebildet. <c>null</c> für leer, <c>und</c> oder nicht erkannte Werte.
    /// </summary>
    public static string? Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return null;
        var value = language.Trim().ToLowerInvariant();
        if (value.Length == 3 && value.All(char.IsAsciiLetterLower))
            return value is "und" or "unk" or "mul" or "zxx" ? null : TerminologyToBibliographic.GetValueOrDefault(value, value);
        var primary = value.Split('-', 2)[0];
        return Bcp47ToBibliographic.GetValueOrDefault(primary);
    }

    /// <summary>BCP 47 (Primärsprache) zu einem ISO-639-2/B-Code, sonst <c>null</c>.</summary>
    public static string? ToBcp47(string? language) =>
        Normalize(language) is { } code ? BibliographicToBcp47.GetValueOrDefault(code) : null;

    /// <summary>Alle Sprachen mit BCP-47-Abbildung, nach Code (<c>GET /playback/languages</c>, Welle 0b H-7).</summary>
    public static IReadOnlyList<(string Code, string Bcp47)> Known { get; } =
        [.. BibliographicToBcp47.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value))];

    /// <summary>Gleiche Sprache nach <see cref="Normalize"/>? Zwei unbekannte sind nie gleich.</summary>
    public static bool Same(string? a, string? b) => Normalize(a) is { } left && left == Normalize(b);
}
