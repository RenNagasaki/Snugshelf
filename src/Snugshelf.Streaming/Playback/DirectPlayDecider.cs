using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Playback;

/// <summary>
/// Decider der Welle 0 (Durchstich, D81): immer Direct Play mit der ersten Video-, der gewünschten oder ersten Audio- und
/// der gewünschten Untertitelspur. Die Regeln aus PLAYBACK („Entscheidungs-Engine“) samt <c>MaxRemoteBitrate</c> setzt <c>m3-direct</c>.
/// </summary>
public sealed class DirectPlayDecider : IPlaybackDecider
{
    public PlaybackDecision Decide(PlaybackDecisionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var streams = input.Version.Files.Where(f => f.MissingSince is null).SelectMany(f => f.Streams).ToList();
        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        var audio = input.AudioStreamId is { } audioId
            ? streams.FirstOrDefault(s => s.Id == audioId)
            : streams.Where(s => s.Type == MediaStreamType.Audio).OrderByDescending(s => s.IsDefault).FirstOrDefault();
        return new PlaybackDecision(
            PlaybackMode.DirectPlay,
            [],
            video?.Id,
            audio?.Id,
            input.SubtitleStreamId,
            Burn: false,
            Container: MediaCodecNames.Container(input.Version.Container),
            VideoCodec: video is null ? null : MediaCodecNames.FromProbe(MediaStreamType.Video, video.Codec),
            AudioCodec: audio is null ? null : MediaCodecNames.FromProbe(MediaStreamType.Audio, audio.Codec),
            MaxBitrate: input.Version.Bitrate,
            Resolution: input.Version.Height is { } height ? $"{height}p" : null);
    }

    /// <summary>Welle 0: Audiospur → Sprache, Untertitelspur → <c>Forced</c>/<c>Always</c>, ausgeschaltet → <c>Off</c>.</summary>
    public ShowPrefsChange? ShowPrefsFor(PlaybackDecisionInput input, PlaybackDecision decision)
    {
        ArgumentNullException.ThrowIfNull(input);
        var streams = input.Version.Files.SelectMany(f => f.Streams).ToList();
        var audio = input.AudioStreamId is { } audioId ? streams.FirstOrDefault(s => s.Id == audioId) : null;
        var subtitle = input.SubtitleStreamId is { } subtitleId ? streams.FirstOrDefault(s => s.Id == subtitleId) : null;
        SubtitleMode? mode = input.SubtitleOff ? SubtitleMode.Off : subtitle is null ? null : subtitle.IsForced ? SubtitleMode.Forced : SubtitleMode.Always;
        return audio is null && mode is null ? null : new ShowPrefsChange(PlaybackLanguages.Normalize(audio?.Language), mode);
    }
}

/// <summary>Direct Play: URL der ersten vorhandenen Datei der Version unter <c>/files</c> (Auslieferung mit Range: <c>m3-direct</c>).</summary>
public sealed class DirectFileUrlFactory : IStreamUrlFactory
{
    public IReadOnlySet<PlaybackMode> Modes { get; } = new HashSet<PlaybackMode> { PlaybackMode.DirectPlay };

    public string CreateUrl(StreamUrlRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var file = request.Version.Files.Where(f => f.MissingSince is null).OrderBy(f => f.Path, StringComparer.Ordinal).First();
        return MediaPaths.File(file.Id, request.Token);
    }
}

/// <summary>Welle 0: nur Software (<c>m3-transcode</c> ersetzt das mit Selbsttest und Encodern).</summary>
public sealed class SoftwareTranscodeCapabilities : ITranscodeCapabilities
{
    public TranscodeCapabilities Current => TranscodeCapabilities.Software;
}
