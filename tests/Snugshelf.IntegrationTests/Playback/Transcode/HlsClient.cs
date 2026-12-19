using System.Globalization;
using System.Net;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.IntegrationTests.Playback.Transcode;

/// <summary>Ein HLS-Client für die Tests von m3-transcode: Playlists und Segmente über <c>/stream</c>, Prüfung per ffprobe.</summary>
public sealed class HlsClient(AuthHost host, DecideResponse decided)
{
    /// <summary>Basis der relativen URIs (<c>api/v1/stream/{id}/{st}/</c>).</summary>
    public string Base { get; } = decided.StreamUrl[..(decided.StreamUrl.LastIndexOf('/') + 1)];

    public Guid SessionId => decided.SessionId;

    public string Token => Uri.UnescapeDataString(Base.Split('/', StringSplitOptions.RemoveEmptyEntries)[4]);

    public Task<HttpResponseMessage> GetAsync(string path, CancellationToken cancellationToken) =>
        PlaybackHarness.GetAnonymousAsync(host, Base + path, cancellationToken);

    /// <summary>Dauern der Segmente aus <c>main.m3u8</c> (über <c>master.m3u8</c>).</summary>
    public async Task<IReadOnlyList<double>> SegmentsAsync(CancellationToken cancellationToken)
    {
        using var master = await GetAsync("master.m3u8", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, master.StatusCode);
        Assert.Equal("no-store", master.Headers.CacheControl?.ToString());
        Assert.Contains("main.m3u8", await master.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        using var media = await GetAsync("main.m3u8", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, media.StatusCode);
        Assert.Equal("no-store", media.Headers.CacheControl?.ToString());
        var text = await media.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains("#EXT-X-ENDLIST", text, StringComparison.Ordinal);
        return text.Split('\n').Where(l => l.StartsWith("#EXTINF:", StringComparison.Ordinal))
            .Select(l => double.Parse(l[8..].TrimEnd(','), CultureInfo.InvariantCulture)).ToList();
    }

    public async Task<byte[]> BytesAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(path, cancellationToken);
        if (response.StatusCode == HttpStatusCode.OK)
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        // Bei 503 den Laufzustand dazu: ein vereinzeltes Hängen von FFmpeg ist sonst nicht einzuordnen (Transcoding/CLAUDE.md › Logs).
        var state = response.StatusCode == HttpStatusCode.ServiceUnavailable ? $" | {host.Service<TranscodeManager>().Inspect(SessionId)}" : string.Empty;
        Assert.Fail($"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(cancellationToken)}{state}");
        return [];
    }
}

/// <summary>Ein Paket aus ffprobe.</summary>
public sealed record ProbedPacket(int Stream, double Pts, double Dts, double Duration, bool Key);

/// <summary>ffprobe über verkettete Segmente (Init + Segmente als eine fMP4-Datei).</summary>
public static class HlsProbe
{
    public static async Task<string> WriteAsync(string folder, IEnumerable<byte[]> parts, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"probe-{Guid.NewGuid():N}.mp4");
        await using var file = File.Create(path);
        foreach (var part in parts)
            await file.WriteAsync(part, cancellationToken);
        return path;
    }

    public static async Task<IReadOnlyList<ProbedPacket>> PacketsAsync(string path, CancellationToken cancellationToken)
    {
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-show_entries", "packet=stream_index,pts_time,dts_time,duration_time,flags",
            "-of", "csv=p=0", path], TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0, result.Errors);
        var packets = new List<ProbedPacket>();
        foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split(',');
            static double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            packets.Add(new ProbedPacket(int.Parse(p[0], CultureInfo.InvariantCulture), D(p[1]), D(p[2]), D(p[3]), p[4].Contains('K', StringComparison.Ordinal)));
        }
        return packets;
    }

    public static async Task<string> StreamsAsync(string path, CancellationToken cancellationToken)
    {
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-show_entries", "stream=codec_type,codec_name", "-of", "csv=p=0", path],
            TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0, result.Errors);
        return string.Join(";", result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Codec, Kanäle und Abtastrate der ersten Audiospur (<c>aac,2,48000</c>).</summary>
    public static async Task<string> AudioAsync(string path, CancellationToken cancellationToken)
    {
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-select_streams", "a:0", "-show_entries",
            "stream=codec_name,channels,sample_rate", "-of", "default=nw=1", path], TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0, result.Errors);
        var values = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        return $"{values.GetValueOrDefault("codec_name")},{values.GetValueOrDefault("channels")},{values.GetValueOrDefault("sample_rate")}";
    }

    /// <summary>
    /// MD5 of the first <paramref name="count"/> packets of audio track <paramref name="audioIndex"/>. A copy remux keeps the
    /// packets, so this tells which source track a segment carries (the fMP4 has no language tag).
    /// </summary>
    public static async Task<IReadOnlyList<string>> AudioPacketHashesAsync(string path, int audioIndex, int count, CancellationToken cancellationToken)
    {
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-select_streams", $"a:{audioIndex.ToString(CultureInfo.InvariantCulture)}",
            "-show_data_hash", "md5", "-show_entries", "packet=data_hash", "-of", "csv=p=0", path], TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0, result.Errors);
        return [.. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.TrimEnd(',')).Take(count)];
    }

    /// <summary>Dekodierte Länge der ersten Audiospur in Sekunden (Samples durch Abtastrate), Dekodierfehler brechen den Test ab.</summary>
    public static async Task<double> DecodedAudioSecondsAsync(string path, CancellationToken cancellationToken)
    {
        var rate = double.Parse((await AudioAsync(path, cancellationToken)).Split(',')[^1], CultureInfo.InvariantCulture);
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-select_streams", "a:0", "-show_entries",
            "frame=nb_samples", "-of", "csv=p=0", path], TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0 && result.Errors.Trim().Length == 0, result.Errors);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Sum(l => double.Parse(l.Trim(','), CultureInfo.InvariantCulture)) / rate;
    }

    /// <summary>Verschiedene Bildgrößen der dekodierten Videobilder (<c>BxH</c>), sortiert.</summary>
    public static async Task<IReadOnlyList<string>> FrameSizesAsync(string path, CancellationToken cancellationToken)
    {
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-select_streams", "v:0", "-show_entries", "frame=width,height",
            "-of", "csv=p=0:s=x", path], TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0, result.Errors);
        return [.. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.TrimEnd('x')).Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Mittlere Helligkeit (0 bis 255) im Rechteck des ersten Bildes ab <paramref name="seconds"/> (Zeit ab Dateianfang).
    /// </summary>
    public static async Task<int> LumaAsync(string path, double seconds, (int X, int Y, int Width, int Height) box, CancellationToken cancellationToken)
    {
        var inv = CultureInfo.InvariantCulture;
        var filter = $"select=gte(t\\,{seconds.ToString("0.###", inv)}),crop={box.Width.ToString(inv)}:{box.Height.ToString(inv)}:{box.X.ToString(inv)}:{box.Y.ToString(inv)},scale=1:1";
        var output = path + $"-{Guid.NewGuid():N}.gray";
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffmpeg!, ["-hide_banner", "-loglevel", "error", "-y", "-i", path, "-vf", filter, "-frames:v", "1",
            "-f", "rawvideo", "-pix_fmt", "gray", output], TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0, result.Errors);
        var bytes = await File.ReadAllBytesAsync(output, cancellationToken);
        File.Delete(output);
        Assert.True(bytes.Length == 1, $"no frame at {seconds} s");
        return bytes[0];
    }

    /// <summary>
    /// Lückenlos: Video ohne Sprung (eine Frame-Dauer Toleranz 1 ms), Audio ohne Lücke über 50 ms und mit höchstens 100 ms
    /// Überlappung an einer Neustart-Grenze (ein bis zwei AAC-Frames), Video deckt <paramref name="seconds"/> ab.
    /// </summary>
    public static void AssertGapless(IReadOnlyList<ProbedPacket> packets, double seconds)
    {
        foreach (var stream in packets.Select(p => p.Stream).Distinct())
        {
            var list = packets.Where(p => p.Stream == stream).ToList();
            var video = stream == 0;
            var byDts = list;
            for (var i = 1; i < byDts.Count; i++)
            {
                var gap = byDts[i].Dts - (byDts[i - 1].Dts + byDts[i - 1].Duration);
                if (video)
                    Assert.True(Math.Abs(gap) < 0.002, $"video jump {gap:0.000} s at {byDts[i].Dts:0.000}");
                else
                    Assert.True(gap is < 0.05 and > -0.1, $"audio gap {gap:0.000} s at {byDts[i].Dts:0.000}");
            }
            if (video)
            {
                var covered = byDts[^1].Dts + byDts[^1].Duration - byDts[0].Dts;
                Assert.True(Math.Abs(covered - seconds) < 0.2, $"video covers {covered:0.000} s, expected {seconds}");
            }
        }
    }
}
