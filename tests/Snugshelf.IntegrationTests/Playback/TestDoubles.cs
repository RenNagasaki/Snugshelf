using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Test-Doubles der Wiedergabe (M3 Welle 0b, Review 2026-11-23 B-9, H-4): ein Decider mit fester Entscheidung und eine
/// HLS-URL-Fabrik, damit <c>m3-sessions</c> Limits für Remux/Transcode und <c>m3-transcode</c> Sessions im Modus Remux
/// oder Transcode testen, bevor der echte Decider (<c>m3-direct</c>) gemergt ist. Einsatz über
/// <c>PlaybackHarness.StartAsync(…, extra: TestDoubles.UseDecision(…))</c>.
/// </summary>
public static class TestDoubles
{
    /// <summary>Ersetzt den Decider und ergänzt die HLS-Fabrik (späteste Registrierung gewinnt).</summary>
    public static Action<IServiceCollection> UseDecision(Func<PlaybackDecisionInput, PlaybackDecision> decide) => services =>
    {
        services.AddSingleton<IPlaybackDecider>(new FixedDecider(decide));
        services.AddSingleton<IStreamUrlFactory, FakeHlsUrlFactory>();
    };

    /// <summary>Immer <paramref name="mode"/> mit den ersten Spuren der Version, Ziel h264/aac in HLS-fMP4.</summary>
    public static Action<IServiceCollection> UseMode(PlaybackMode mode) => UseDecision(input => FixedDecider.For(input, mode));
}

/// <summary>Decider mit fester Regel. <see cref="ShowPrefsFor"/> merkt nichts.</summary>
public sealed class FixedDecider(Func<PlaybackDecisionInput, PlaybackDecision> decide) : IPlaybackDecider
{
    public PlaybackDecision Decide(PlaybackDecisionInput input) => decide(input);

    public ShowPrefsChange? ShowPrefsFor(PlaybackDecisionInput input, PlaybackDecision decision) => null;

    /// <summary>Entscheidung im Modus <paramref name="mode"/>: erste Video- und Audiospur, gewünschter Untertitel.</summary>
    public static PlaybackDecision For(PlaybackDecisionInput input, PlaybackMode mode)
    {
        ArgumentNullException.ThrowIfNull(input);
        var streams = input.Version.Files.Where(f => f.MissingSince is null).SelectMany(f => f.Streams).OrderBy(s => s.Index).ToList();
        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        var audio = input.AudioStreamId ?? streams.FirstOrDefault(s => s.Type == MediaStreamType.Audio)?.Id;
        var copy = mode != PlaybackMode.Transcode;
        return new PlaybackDecision(mode, mode == PlaybackMode.DirectPlay ? [] : [PlaybackReasons.ContainerUnsupported], video?.Id, audio,
            input.SubtitleStreamId, Burn: false,
            Container: mode == PlaybackMode.DirectPlay ? MediaCodecNames.Container(input.Version.Container) : MediaContainers.HlsFmp4,
            VideoCodec: VideoCodecs.H264, AudioCodec: AudioCodecs.Aac, MaxBitrate: input.Version.Bitrate,
            Resolution: input.Version.Height is { } height ? $"{height}p" : null, VideoCopy: copy, AudioCopy: copy,
            VideoRange: VideoRanges.Sdr);
    }
}

/// <summary>HLS-URL für Remux und Transcode über <see cref="MediaPaths.Stream"/> (<c>master.m3u8</c>), ohne Auslieferung.</summary>
public sealed class FakeHlsUrlFactory : IStreamUrlFactory
{
    public IReadOnlySet<PlaybackMode> Modes { get; } = new HashSet<PlaybackMode> { PlaybackMode.Remux, PlaybackMode.Transcode };

    public string CreateUrl(StreamUrlRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return MediaPaths.Stream(request.SessionId, request.Token, StreamRevision.Of(request.Decision), "master.m3u8");
    }
}
