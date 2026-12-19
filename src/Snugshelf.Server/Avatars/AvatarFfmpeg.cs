using System.Globalization;
using System.Text.Json;
using Snugshelf.Core.Avatars;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Server.Avatars;

/// <summary>What the FFmpeg build offers for avatar output, read once from <c>-encoders</c>.</summary>
/// <param name="AnimatedWebp">Encoder <c>libwebp_anim</c>: animations become animated WebP, otherwise GIF.</param>
/// <param name="StaticWebp">Encoder <c>libwebp</c>: still images become WebP, otherwise PNG.</param>
public sealed record AvatarCodecs(bool AnimatedWebp, bool StaticWebp)
{
    public static AvatarCodecs Parse(string encoders) =>
        new(Lists(encoders, "libwebp_anim"), Lists(encoders, "libwebp"));

    /// <summary>A capability line is <c> FLAGS name  description</c>; the name is the second column.</summary>
    private static bool Lists(string output, string name) =>
        output.Split('\n').Any(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var column, ..] && column == name);
}

/// <summary>One FFmpeg run: the arguments and the file they write.</summary>
public sealed record AvatarCommand(IReadOnlyList<string> Arguments, string Output, string Extension);

/// <summary>
/// FFmpeg for avatars (D155) through <see cref="FfmpegTools"/>: the demuxer is forced per sniffed type and only the
/// file protocol is allowed, so an upload can never make FFmpeg open another resource.
/// </summary>
public static class AvatarFfmpeg
{
    public static string Demuxer(AvatarImageType type) => type switch
    {
        AvatarImageType.Gif => "gif",
        AvatarImageType.Png => "png_pipe",
        AvatarImageType.Jpeg => "jpeg_pipe",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static IReadOnlyList<string> ProbeArguments(string demuxer, string input) =>
    [
        "-v", "error", "-protocol_whitelist", "file", "-f", demuxer, "-select_streams", "v:0", "-count_packets",
        "-show_entries", "stream=width,height,nb_read_packets:stream_side_data=rotation", "-of", "json", "file:" + input,
    ];

    /// <summary>Size and frames from ffprobe's JSON; a quarter turn swaps the sides, as browsers show the image.</summary>
    public static AvatarImageInfo? ParseProbe(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
                return null;
            var stream = streams[0];
            if (!stream.TryGetProperty("width", out var w) || !stream.TryGetProperty("height", out var h)
                || !stream.TryGetProperty("nb_read_packets", out var p)
                || !int.TryParse(p.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var frames))
                return null;
            int width = w.GetInt32(), height = h.GetInt32();
            if (stream.TryGetProperty("side_data_list", out var sideData)
                && sideData.EnumerateArray().Any(s => s.TryGetProperty("rotation", out var r) && r.TryGetDouble(out var degrees) && Math.Abs(degrees) % 180 == 90))
                (width, height) = (height, width);
            return new AvatarImageInfo(width, height, frames);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Crop and scale <paramref name="input"/> into <paramref name="outputStem"/> plus the extension: an animation (more than one frame) becomes
    /// animated WebP or a GIF with a generated palette, a still image WebP or PNG, depending on <paramref name="codecs"/>.
    /// </summary>
    public static AvatarCommand Process(string demuxer, string input, string outputStem, AvatarTargetKind kind, AvatarCrop crop, bool animated,
        AvatarCodecs codecs)
    {
        ArgumentNullException.ThrowIfNull(crop);
        ArgumentNullException.ThrowIfNull(codecs);
        var (width, height) = AvatarRules.OutputSize(kind, crop);
        var geometry = string.Create(CultureInfo.InvariantCulture,
            $"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y},scale={width}:{height}:flags=lanczos");
        List<string> args =
        [
            "-nostdin", "-hide_banner", "-v", "error", "-xerror", "-threads", "1",
            "-protocol_whitelist", "file", "-f", demuxer, "-i", "file:" + input, "-an", "-sn", "-dn",
        ];
        string extension;
        if (animated && codecs.AnimatedWebp)
        {
            args.AddRange(["-map", "0:v:0", "-vf", geometry, "-fps_mode", "passthrough", "-c:v", "libwebp_anim", "-lossless", "0", "-q:v", "80", "-loop", "0", "-f", "webp"]);
            extension = AvatarFileNames.Webp;
        }
        else if (animated)
        {
            args.AddRange(["-filter_complex", $"[0:v:0]{geometry},split[a][b];[a]palettegen=reserve_transparent=1[p];[b][p]paletteuse[out]",
                "-map", "[out]", "-fps_mode", "passthrough", "-loop", "0", "-f", "gif"]);
            extension = AvatarFileNames.Gif;
        }
        else if (codecs.StaticWebp)
        {
            args.AddRange(["-map", "0:v:0", "-vf", geometry, "-frames:v", "1", "-c:v", "libwebp", "-q:v", "85", "-f", "webp"]);
            extension = AvatarFileNames.Webp;
        }
        else
        {
            args.AddRange(["-map", "0:v:0", "-vf", geometry, "-frames:v", "1", "-c:v", "png", "-update", "1", "-f", "image2"]);
            extension = AvatarFileNames.Png;
        }
        var output = outputStem + "." + extension;
        args.AddRange(["-y", "file:" + output]);
        return new AvatarCommand(args, output, extension);
    }
}
