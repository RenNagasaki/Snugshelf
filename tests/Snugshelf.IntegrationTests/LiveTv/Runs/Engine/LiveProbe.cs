using System.Globalization;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>
/// Checks on decoded live output: gapless video and audio with audio coverage, A/V start alignment, and the strength of a
/// tone in the audio (Goertzel over PCM, or a bandpass RMS through <c>astats</c>) for the channel audio rule and pins.
/// </summary>
public static class LiveProbe
{
    private const int Rate = 48_000;

    /// <summary>One AAC frame in seconds (1024 samples at 48 kHz).</summary>
    public const double AacFrameSeconds = 1024.0 / Rate;

    /// <summary>
    /// <see cref="HlsProbe.AssertGapless"/> plus audio coverage: the decoded samples of the first audio track cover
    /// <paramref name="expectedSeconds"/> within one AAC frame below and 0.1 s above (a restart overlap). The per-packet
    /// check alone misses lost samples, because the fMP4 muxer stretches the duration of the packet before a timestamp gap.
    /// </summary>
    public static async Task AssertGaplessWithAudioAsync(string probe, double expectedSeconds, CancellationToken cancellationToken)
    {
        HlsProbe.AssertGapless(await HlsProbe.PacketsAsync(probe, cancellationToken), expectedSeconds);
        var decoded = await HlsProbe.DecodedAudioSecondsAsync(probe, cancellationToken);
        Assert.True(decoded >= expectedSeconds - AacFrameSeconds - 1e-9 && decoded <= expectedSeconds + 0.1,
            $"decoded audio {decoded.ToString("0.000000", CultureInfo.InvariantCulture)} s, expected {expectedSeconds} s (-1 AAC frame, +0.1 s)");
    }

    /// <summary>Seconds from the first video packet to the first audio packet of <paramref name="probe"/>.</summary>
    public static async Task<double> AudioStartOffsetAsync(string probe, CancellationToken cancellationToken)
    {
        var packets = await HlsProbe.PacketsAsync(probe, cancellationToken);
        return packets.Where(p => p.Stream == 1).Min(p => p.Pts) - packets.Where(p => p.Stream == 0).Min(p => p.Pts);
    }

    /// <summary>
    /// Goertzel power of each frequency in the first audio track of <paramref name="path"/>, decoded to mono 48 kHz PCM
    /// (skipping the first 0.1 s, where the AAC priming and loudnorm settle).
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, double>> TonePowersAsync(string path, IReadOnlyList<int> frequencies, CancellationToken cancellationToken)
    {
        var raw = path + $"-{Guid.NewGuid():N}.pcm";
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffmpeg!, ["-hide_banner", "-loglevel", "error", "-y", "-i", path, "-map", "0:a:0", "-ac", "1",
            "-ar", Rate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", raw], TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0, result.Errors);
        var bytes = await File.ReadAllBytesAsync(raw, cancellationToken);
        File.Delete(raw);
        var samples = new double[bytes.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768.0;
        var skip = Math.Min(samples.Length, Rate / 10);
        return frequencies.ToDictionary(f => f, f => Goertzel(samples.AsSpan(skip), f));
    }

    /// <summary>The frequency of <paramref name="frequencies"/> with the most power.</summary>
    public static async Task<int> DominantAsync(string path, IReadOnlyList<int> frequencies, CancellationToken cancellationToken)
    {
        var powers = await TonePowersAsync(path, frequencies, cancellationToken);
        var best = powers.MaxBy(p => p.Value);
        Assert.True(best.Value > 10 * powers.Where(p => p.Key != best.Key).Max(p => p.Value), $"no clear tone: {string.Join(", ", powers)}");
        return best.Key;
    }

    /// <summary>
    /// Overall RMS level in dB (FFmpeg <c>astats</c>) of the first audio track of <paramref name="path"/>, decoded to mono,
    /// after three 100 Hz wide bandpass filters around <paramref name="frequency"/>.
    /// </summary>
    public static async Task<double> BandRmsDbAsync(string path, int frequency, CancellationToken cancellationToken)
    {
        const string Label = "RMS level dB:";
        // One 100 Hz biquad lets a 1000 Hz tone through a 440 Hz band at only -18 dB (measured); three in a row reach -54 dB.
        var band = $"bandpass=f={frequency.ToString(CultureInfo.InvariantCulture)}:width_type=h:w=100";
        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffmpeg!, ["-hide_banner", "-nostats", "-i", path, "-map", "0:a:0", "-ac", "1",
            "-af", $"{band},{band},{band},astats", "-f", "null", "-"],
            TimeSpan.FromMinutes(1), cancellationToken);
        Assert.True(result.ExitCode == 0, result.Errors);
        var line = result.Errors.Split('\n').LastOrDefault(l => l.Contains(Label, StringComparison.Ordinal));
        Assert.True(line is not null, $"no astats output: {result.Errors}");
        var value = line[(line.IndexOf(Label, StringComparison.Ordinal) + Label.Length)..].Trim();
        return value == "-inf" ? double.NegativeInfinity : double.Parse(value, CultureInfo.InvariantCulture);
    }

    private static double Goertzel(ReadOnlySpan<double> samples, int frequency)
    {
        var coefficient = 2 * Math.Cos(2 * Math.PI * frequency / Rate);
        double previous = 0, beforePrevious = 0;
        foreach (var sample in samples)
        {
            var current = sample + (coefficient * previous) - beforePrevious;
            beforePrevious = previous;
            previous = current;
        }
        return (previous * previous) + (beforePrevious * beforePrevious) - (coefficient * previous * beforePrevious);
    }
}
