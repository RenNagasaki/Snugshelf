using System.Globalization;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Engine;

/// <summary>Checks on decoded live output: the strength of a tone in the audio (Goertzel over PCM) for the channel audio rule.</summary>
public static class LiveProbe
{
    private const int Rate = 48_000;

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
