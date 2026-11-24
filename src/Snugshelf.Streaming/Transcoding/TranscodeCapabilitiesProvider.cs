using Snugshelf.Core.Configuration;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>Werte von <c>Transcode:Hardware</c> und die FFmpeg-Encoder je Familie und Ziel-Codec (PLAYBACK „Hardware“).</summary>
public static class HardwareKinds
{
    public const string None = "none";
    public const string Nvenc = "nvenc";
    public const string Vaapi = "vaapi";
    public const string Qsv = "qsv";

    /// <summary>Hardware-Familien in der Reihenfolge, in der der Selbsttest sie vorschlägt.</summary>
    public static IReadOnlyList<string> Hardware { get; } = [Nvenc, Qsv, Vaapi];

    /// <summary>FFmpeg-Encoder einer Familie für einen Ziel-Codec (<see cref="VideoCodecs"/>), sonst <c>null</c>.</summary>
    public static string? Encoder(string family, string? codec) => (family, codec) switch
    {
        (None, VideoCodecs.H264) => "libx264",
        (None, VideoCodecs.Hevc) => "libx265",
        (Nvenc, VideoCodecs.H264) => "h264_nvenc",
        (Nvenc, VideoCodecs.Hevc) => "hevc_nvenc",
        (Vaapi, VideoCodecs.H264) => "h264_vaapi",
        (Vaapi, VideoCodecs.Hevc) => "hevc_vaapi",
        (Qsv, VideoCodecs.H264) => "h264_qsv",
        (Qsv, VideoCodecs.Hevc) => "hevc_qsv",
        _ => null,
    };

    /// <summary>Familie eines Encoder-Namens.</summary>
    public static string FamilyOf(string encoder) => encoder switch
    {
        _ when encoder.EndsWith("_nvenc", StringComparison.Ordinal) => Nvenc,
        _ when encoder.EndsWith("_vaapi", StringComparison.Ordinal) => Vaapi,
        _ when encoder.EndsWith("_qsv", StringComparison.Ordinal) => Qsv,
        _ => None,
    };
}

/// <summary>Was das installierte FFmpeg kann (<c>-encoders</c>, <c>-filters</c>), einmal je Prozess gelesen.</summary>
public sealed class FfmpegFeatures
{
    private readonly Lazy<(HashSet<string> Encoders, HashSet<string> Filters, HashSet<string> HwAccels)> _features = new(Read);

    public IReadOnlySet<string> Encoders => _features.Value.Encoders;

    public IReadOnlySet<string> Filters => _features.Value.Filters;

    /// <summary>Namen aus <c>-hwaccels</c> (<c>cuda</c>, <c>vaapi</c>, <c>qsv</c> …).</summary>
    public IReadOnlySet<string> HwAccels => _features.Value.HwAccels;

    private static (HashSet<string>, HashSet<string>, HashSet<string>) Read()
    {
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
            return ([], [], []);
        return (Names(ffmpeg, "-encoders"), Names(ffmpeg, "-filters"), HwAccelNames(ffmpeg));
    }

    /// <summary>Eine Zeile je Name nach der Überschrift „Hardware acceleration methods:“.</summary>
    private static HashSet<string> HwAccelNames(string ffmpeg)
    {
        var result = FfmpegTools.RunAsync(ffmpeg, ["-hide_banner", "-hwaccels"], TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.Contains(' ', StringComparison.Ordinal) && !l.EndsWith(':'))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<string> Names(string ffmpeg, string list)
    {
        // Einmal je Prozess und kurz (< 100 ms), deshalb hier synchron.
        var result = FfmpegTools.RunAsync(ffmpeg, ["-hide_banner", list], TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length is >= 2 and <= 6 && !parts[0].Contains('=', StringComparison.Ordinal))
                names.Add(parts[1]);
        }
        return names;
    }
}

/// <summary>
/// <see cref="ITranscodeCapabilities"/> aus <c>Transcode:Hardware</c> und dem installierten FFmpeg (ersetzt
/// <c>SoftwareTranscodeCapabilities</c> per Registrierung). Hardware gilt als verfügbar, wenn ihr H.264-Encoder in FFmpeg
/// steckt und das Gerät da ist (NVENC: <c>/dev/nvidiactl</c>, VAAPI/QSV: <c>Transcode:VaapiDevice</c>). Ob er wirklich
/// kodiert, zeigt erst der Selbsttest bzw. der Start einer Session (Rückfall auf Software je Session).
/// </summary>
public sealed class TranscodeCapabilitiesProvider(SnugshelfSettings settings, FfmpegFeatures features) : ITranscodeCapabilities
{
    private readonly Lazy<TranscodeCapabilities> _current = new(() => Detect(settings, features));

    public TranscodeCapabilities Current => _current.Value;

    private static TranscodeCapabilities Detect(SnugshelfSettings settings, FfmpegFeatures features)
    {
        var hardware = (settings.Transcode.Hardware ?? HardwareKinds.None).Trim().ToLowerInvariant();
        var encoders = features.Encoders;
        var available = hardware != HardwareKinds.None
            && HardwareKinds.Encoder(hardware, VideoCodecs.H264) is { } h264 && encoders.Contains(h264)
            && DevicePresent(hardware, settings.Transcode.VaapiDevice);

        var video = new List<string>();
        var targets = new List<string> { VideoCodecs.H264 };
        if (available)
        {
            foreach (var codec in new[] { VideoCodecs.H264, VideoCodecs.Hevc })
            {
                if (HardwareKinds.Encoder(hardware, codec) is { } name && encoders.Contains(name))
                {
                    video.Add(name);
                    if (!targets.Contains(codec))
                        targets.Add(codec);
                }
            }
        }
        video.Add("libx264");
        var decode = available && hardware == HardwareKinds.Nvenc && features.HwAccels.Contains("cuda");
        return new TranscodeCapabilities(hardware, video, available, targets, decode);
    }

    private static bool DevicePresent(string hardware, string vaapiDevice) => hardware switch
    {
        HardwareKinds.Nvenc => File.Exists("/dev/nvidiactl") || File.Exists("/proc/driver/nvidia/version"),
        HardwareKinds.Vaapi or HardwareKinds.Qsv => File.Exists(vaapiDevice),
        _ => false,
    };
}
