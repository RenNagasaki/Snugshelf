using System.Globalization;
using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Devices;
using Snugshelf.IntegrationTests.LiveTv.Runs.Engine;
using Snugshelf.IntegrationTests.Playback.Transcode;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>
/// A real IPTV client (work package m6-iptv, acceptance "real FFmpeg"): FFmpeg opens the stream URL of the M3U of a real
/// channel run on a host listening on a loopback port, follows the 302 and decodes two segments of video and audio.
/// Real FFmpeg (jellyfin-ffmpeg 8.1.3 in CI), skipped without it like the engine tests. Both providers.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class IptvFfmpegClientTests(PostgresFixture postgres)
{
    private const double Seconds = 12;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Decoded seconds per stream index from FFmpeg's <c>framecrc</c> output (time base lines, then one line per frame).</summary>
    private static Dictionary<int, double> DecodedSeconds(string framecrc)
    {
        var timeBases = new Dictionary<int, double>();
        var ticks = new Dictionary<int, long>();
        foreach (var line in framecrc.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("#tb ", StringComparison.Ordinal))
            {
                var parts = line[4..].Split(':', StringSplitOptions.TrimEntries);
                var fraction = parts[1].Split('/');
                timeBases[int.Parse(parts[0], CultureInfo.InvariantCulture)] =
                    double.Parse(fraction[0], CultureInfo.InvariantCulture) / double.Parse(fraction[1], CultureInfo.InvariantCulture);
            }
            else if (!line.StartsWith('#'))
            {
                var fields = line.Split(',', StringSplitOptions.TrimEntries);
                var stream = int.Parse(fields[0], CultureInfo.InvariantCulture);
                ticks[stream] = ticks.GetValueOrDefault(stream) + long.Parse(fields[3], CultureInfo.InvariantCulture);
            }
        }
        return ticks.ToDictionary(t => t.Key, t => t.Value * timeBases[t.Key]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Ffmpeg_plays_the_stream_url_of_the_m3u_and_decodes_two_segments_of_video_and_audio(DatabaseKind kind)
    {
        await using var rig = await LiveRunRig.StartAsync(kind, postgres, settings: [(TestHost.LoopbackSetting, "true")]);
        var address = rig.Host.Host.BaseAddress!;
        var key = await ApiKeyApi.CreateAsync(rig.Host, rig.Play.Second.AccessToken);
        var m3u = await rig.Host.Client.GetStringAsync("/api/v1/iptv/channels.m3u?api_key=" + Uri.EscapeDataString(key.Key), Ct);
        var streamUrl = Assert.Single(m3u.Split('\n'), l => l.EndsWith(".m3u8?api_key=" + Uri.EscapeDataString(key.Key), StringComparison.Ordinal));
        Assert.Equal(new Uri(address, $"/api/v1/iptv/channels/{rig.ChannelId}/stream.m3u8").AbsoluteUri + "?api_key=" + Uri.EscapeDataString(key.Key),
            streamUrl);

        // The tune-in starts the run; FFmpeg starts 3 segments from the end, so the window gets 6 ready cells first.
        await rig.MoveToAsync(rig.At(1));
        using (var tune = await rig.Host.Client.GetAsync(streamUrl, Ct))
        {
            Assert.Equal(HttpStatusCode.Found, tune.StatusCode);
            var playlist = tune.Headers.Location!.AbsolutePath.TrimStart('/');
            await rig.PlaylistUntilAsync(playlist, p => p.Segments[^1].Sequence == 2);
            await rig.MoveToAsync(rig.At(14));
            await rig.PlaylistUntilAsync(playlist, p => p.Segments[^1].Sequence == 5);
        }

        var result = await FfmpegTools.RunAsync(FfmpegTools.Ffmpeg!,
            ["-hide_banner", "-loglevel", "error", "-nostdin", "-i", streamUrl, "-t", Seconds.ToString(CultureInfo.InvariantCulture),
                "-map", "0:v:0", "-map", "0:a:0", "-f", "framecrc", "-"],
            TimeSpan.FromMinutes(1), Ct);

        Assert.True(result.ExitCode == 0 && !result.TimedOut, $"exit {result.ExitCode}: {result.Errors} | {rig.Describe()}");
        var decoded = DecodedSeconds(result.Output);
        Assert.Equal([0, 1], decoded.Keys.Order());
        Assert.True(Math.Abs(decoded[0] - Seconds) <= (1.0 / 25) + 1e-9, $"video {decoded[0]} s");
        Assert.True(Math.Abs(decoded[1] - Seconds) <= LiveProbe.AacFrameSeconds + 1e-9, $"audio {decoded[1]} s");
    }
}
