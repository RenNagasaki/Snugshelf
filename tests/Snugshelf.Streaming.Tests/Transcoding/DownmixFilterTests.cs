using System.Globalization;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.Tests.Transcoding;

/// <summary>
/// <see cref="DownmixFilter"/> through the installed ffmpeg: a tone on one channel of a surround source lands on the stereo
/// sides with the renormalized gains (centre 1.0, fronts 0.707, surrounds 0.5 over their sum), LFE is dropped, stereo
/// passes unchanged. Skips without ffmpeg.
/// </summary>
public sealed class DownmixFilterTests
{
    // sine's default amplitude is 1/8, so its RMS is 0.125 / sqrt(2).
    private const double ToneRms = 0.125 / 1.4142135623730951;

    private const double Five = 1 + 0.707 + 0.5;

    private const double Seven = 1 + 0.707 + 0.5 + 0.5;

    [Theory]
    [InlineData("5.1", "FC", 1 / Five, 1 / Five)]
    [InlineData("5.1", "FL", 0.707 / Five, 0)]
    [InlineData("5.1", "BR", 0, 0.5 / Five)]
    [InlineData("5.1", "LFE", 0, 0)]
    [InlineData("5.1(side)", "FC", 1 / Five, 1 / Five)]
    [InlineData("5.1(side)", "SL", 0.5 / Five, 0)]
    [InlineData("5.1(side)", "LFE", 0, 0)]
    [InlineData("7.1", "FC", 1 / Seven, 1 / Seven)]
    [InlineData("7.1", "SR", 0, 0.5 / Seven)]
    [InlineData("7.1", "BL", 0.5 / Seven, 0)]
    [InlineData("stereo", "FL", 1, 0)]
    [InlineData("mono", "FC", 1, 1)]
    public async Task A_tone_on_one_source_channel_reaches_the_sides_with_the_formula_gains(string layout, string channel, double left, double right)
    {
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
        {
            Assert.Skip("ffmpeg not found");
            return;
        }
        var folder = Directory.CreateTempSubdirectory("snugshelf-downmix-");
        try
        {
            var output = Path.Combine(folder.FullName, "out.f32");
            string[] args =
            [
                "-hide_banner", "-nostdin", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", $"sine=f=1000:sample_rate=48000:d=1,pan={layout}|{channel}=c0",
                "-af", DownmixFilter.Stereo, "-c:a", "pcm_f32le", "-f", "f32le", output,
            ];
            var result = await FfmpegTools.RunAsync(ffmpeg, args, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
            Assert.True(result.ExitCode == 0, result.Errors);

            var (leftRms, rightRms) = StereoRms(await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken));

            Assert.Equal(left * ToneRms, leftRms, 0.002);
            Assert.Equal(right * ToneRms, rightRms, 0.002);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    [InlineData(6, false)]
    [InlineData(null, false)]
    public void Only_a_stereo_target_takes_the_filter(int? channels, bool expected) =>
        Assert.Equal(expected, DownmixFilter.Applies(channels));

    private static (double Left, double Right) StereoRms(byte[] samples)
    {
        var frames = samples.Length / 8;
        Assert.True(frames > 40_000, frames.ToString(CultureInfo.InvariantCulture));
        double left = 0, right = 0;
        for (var i = 0; i < frames; i++)
        {
            var l = BitConverter.ToSingle(samples, i * 8);
            var r = BitConverter.ToSingle(samples, (i * 8) + 4);
            left += l * l;
            right += r * r;
        }
        return (Math.Sqrt(left / frames), Math.Sqrt(right / frames));
    }
}
