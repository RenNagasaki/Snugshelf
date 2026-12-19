using System.Globalization;
using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Scanning.Chapters;

namespace Snugshelf.Scanning.Probing;

/// <summary>
/// Liest die Ausgabe von <c>ffprobe -print_format json -show_format -show_streams</c>. Eigene Klasse ohne Prozess, damit die
/// Abbildung (HDR, Sprachen, Bild-Anhänge) mit gespeicherten Ausgaben testbar ist.
/// </summary>
public static class FfprobeOutput
{
    private const int MaxTitleLength = 500;
    private const int MaxCodecLength = 64;
    private const int MaxLanguageLength = 35;

    public static ProbeResult? Parse(string json, string path) => Parse(json, path, out _);

    /// <summary><paramref name="droppedChapters"/>: chapters beyond <see cref="FfprobeChapters.MaxChapters"/>.</summary>
    public static ProbeResult? Parse(string json, string path, out int droppedChapters)
    {
        droppedChapters = 0;
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(path);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var format = root.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.Object ? f : default;
            var streams = new List<ProbedStream>();
            int? width = null, height = null;
            string? range = null;
            if (root.TryGetProperty("streams", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in list.EnumerateArray())
                {
                    if (Map(stream) is not { } mapped)
                        continue;
                    streams.Add(mapped);
                    if (mapped.Type == MediaStreamType.Video && width is null)
                    {
                        width = Int(stream, "width");
                        height = Int(stream, "height");
                        range = VideoRange(stream);
                    }
                }
            }

            var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            var duration = format.ValueKind == JsonValueKind.Object ? Double(format, "duration") : null;
            return new ProbeResult(
                Container: extension.Length is > 0 and <= MaxCodecLength ? extension : null,
                Bitrate: format.ValueKind == JsonValueKind.Object ? Long(format, "bit_rate") : null,
                Width: width,
                Height: height,
                VideoRange: range,
                Runtime: duration is > 0 and < 1e7 ? TimeSpan.FromSeconds(duration.Value) : null,
                Streams: streams,
                Chapters: FfprobeChapters.Parse(root, out droppedChapters));
        }
    }

    private static ProbedStream? Map(JsonElement stream)
    {
        var codecType = String(stream, "codec_type");
        var disposition = stream.TryGetProperty("disposition", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
        MediaStreamType type;
        switch (codecType)
        {
            case "video":
                // Cover-Bilder in MKV/MP4 sind „video“ mit attached_pic, keine Spur.
                if (Flag(disposition, "attached_pic"))
                    return null;
                type = MediaStreamType.Video;
                break;
            case "audio":
                type = MediaStreamType.Audio;
                break;
            case "subtitle":
                type = MediaStreamType.Subtitle;
                break;
            default:
                return null;
        }
        var video = type == MediaStreamType.Video;
        var tags = stream.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
        var language = tags.ValueKind == JsonValueKind.Object ? Tag(tags, "language") : null;
        if (language is "und" or "unk" or "")
            language = null;
        return new ProbedStream(
            Index: Int(stream, "index") ?? 0,
            Type: type,
            Codec: Cut(String(stream, "codec_name"), MaxCodecLength),
            Language: Cut(language, MaxLanguageLength),
            Title: Cut(tags.ValueKind == JsonValueKind.Object ? Tag(tags, "title") : null, MaxTitleLength),
            Channels: type == MediaStreamType.Audio ? Int(stream, "channels") : null,
            IsDefault: Flag(disposition, "default"),
            IsForced: Flag(disposition, "forced"),
            Profile: video ? Cut(String(stream, "profile"), MaxCodecLength) : null,
            Level: video && Int(stream, "level") is > 0 and var level ? level : null,
            BitDepth: video ? BitDepth(stream) : null,
            Width: video && Int(stream, "width") is > 0 and var w ? w : null,
            Height: video && Int(stream, "height") is > 0 and var h ? h : null,
            SampleRate: type == MediaStreamType.Audio && Int(stream, "sample_rate") is > 0 and var rate ? rate : null,
            FrameRate: video ? FrameRate(stream) : null);
    }

    /// <summary>Bilder je Sekunde aus <c>avg_frame_rate</c>, sonst <c>r_frame_rate</c> (Bruch wie <c>24000/1001</c>), sonst <c>null</c>.</summary>
    private static double? FrameRate(JsonElement stream)
    {
        foreach (var name in (string[])["avg_frame_rate", "r_frame_rate"])
        {
            if (Ratio(String(stream, name)) is { } rate)
                return rate;
        }
        return null;
    }

    /// <summary>Bruch <c>a/b</c> mit Ergebnis in (0, 1000), sonst <c>null</c> (<c>0/0</c> bei unbekannter Rate).</summary>
    internal static double? Ratio(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        var slash = value.IndexOf('/', StringComparison.Ordinal);
        if (!double.TryParse(slash < 0 ? value : value[..slash], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator))
            return null;
        var denominator = 1d;
        if (slash >= 0 && !double.TryParse(value[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out denominator))
            return null;
        if (denominator <= 0)
            return null;
        var rate = numerator / denominator;
        return rate is > 0 and < 1000 ? rate : null;
    }

    /// <summary><c>bits_per_raw_sample</c>, sonst aus <c>pix_fmt</c> (<c>yuv420p10le</c> → 10), sonst 8 bei bekanntem Format.</summary>
    private static int? BitDepth(JsonElement stream)
    {
        if (Int(stream, "bits_per_raw_sample") is > 0 and <= 16 and var bits)
            return bits;
        if (String(stream, "pix_fmt") is not { Length: > 0 } format)
            return null;
        if (format.Contains("p16", StringComparison.Ordinal))
            return 16;
        if (format.Contains("p12", StringComparison.Ordinal))
            return 12;
        if (format.Contains("p10", StringComparison.Ordinal))
            return 10;
        return 8;
    }

    /// <summary><c>SDR</c>, <c>HDR10</c>, <c>HLG</c> oder <c>DV</c> (Dolby Vision über die Side-Data der Spur).</summary>
    private static string VideoRange(JsonElement stream)
    {
        if (stream.TryGetProperty("side_data_list", out var sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in sideData.EnumerateArray())
            {
                var kind = String(entry, "side_data_type");
                if (kind is not null && kind.Contains("DOVI", StringComparison.OrdinalIgnoreCase))
                    return "DV";
            }
        }
        if (String(stream, "codec_name") is "dvhe" or "dvh1")
            return "DV";
        return String(stream, "color_transfer") switch
        {
            "smpte2084" => "HDR10",
            "arib-std-b67" => "HLG",
            _ => "SDR",
        };
    }

    internal static string? Tag(JsonElement tags, string name)
    {
        foreach (var property in tags.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        }
        return null;
    }

    private static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == 1;

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement element, string name) => element.TryGetProperty(name, out var value) switch
    {
        true when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var i) => i,
        true when value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => i,
        _ => null,
    };

    private static long? Long(JsonElement element, string name) => element.TryGetProperty(name, out var value) switch
    {
        true when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var l) => l,
        true when value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) => l,
        _ => null,
    };

    private static double? Double(JsonElement element, string name) => element.TryGetProperty(name, out var value) switch
    {
        true when value.ValueKind == JsonValueKind.Number => value.GetDouble(),
        true when value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) => v,
        _ => null,
    };

    /// <summary>At most <paramref name="max"/> UTF-16 code units without splitting a surrogate pair.</summary>
    internal static string? Cut(string? value, int max)
    {
        if (value is null || value.Length <= max)
            return value;
        return char.IsHighSurrogate(value[max - 1]) ? value[..(max - 1)] : value[..max];
    }
}
