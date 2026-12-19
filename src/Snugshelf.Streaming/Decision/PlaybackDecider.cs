using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Decision;

/// <summary>
/// Entscheidungs-Engine (PLAYBACK „Entscheidungs-Engine“, D81, D82), ersetzt <c>DirectPlayDecider</c> per Registrierung
/// (<c>DirectModule</c>). Regeln in Reihenfolge:
/// <list type="number">
/// <item>Container, Video (Codec, Profil, Bittiefe, Level, HDR), Audio (Codec, Kanäle), Bitrate, Auflösung und Untertitel
/// passen → Direct Play.</item>
/// <item>Das Video passt (Codec, Profil, HDR, Bitrate, Auflösung), aber Container oder Audio nicht → Remux nach HLS-fMP4,
/// <see cref="PlaybackDecision.VideoCopy"/> immer, Audio wird ggf. umkodiert.</item>
/// <item>Direct play only with the audio track a browser plays from the file by itself (default disposition, otherwise the
/// first audio track of <see cref="MediaParts.Primary"/>); another chosen track gives remux with
/// <see cref="PlaybackReasons.AudioTrackNotDefault"/> and keeps the choice (D133).</item>
/// <item>Sonst Transcode: Video wird umkodiert (auch bei gleichem Codec über der Bitrate), einzubrennende Bild-Untertitel
/// (<see cref="PlaybackDecision.Burn"/>), HDR → SDR per Tonemapping (<see cref="PlaybackDecision.VideoRange"/> <c>sdr</c>).</item>
/// <item>Forced transcode (<see cref="PlaybackDecisionInput.Fallback"/>, D157 (10)): always transcode with video re-encoded,
/// reason <see cref="PlaybackReasons.ClientDecodeError"/>, the marker carried into <see cref="PlaybackDecision.Fallback"/>.</item>
/// </list>
/// Begründungen nur aus <see cref="PlaybackReasons"/>, für die Anzeige. <c>m3-transcode</c> liest nur die Zielfelder.
/// Rein rechnend, alle Eingaben lädt <c>DecideFlow</c>.
/// </summary>
public sealed class PlaybackDecider : IPlaybackDecider
{
    /// <summary>Ziel-Audio beim Umkodieren, in dieser Reihenfolge, wenn das Gerät es kann.</summary>
    private static readonly string[] AudioTargets = [AudioCodecs.Aac, AudioCodecs.Opus, AudioCodecs.Eac3, AudioCodecs.Ac3, AudioCodecs.Mp3];

    public PlaybackDecision Decide(PlaybackDecisionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var tracks = TrackSelection.Select(input);
        var profile = input.Profile;
        var context = input.Context;
        var version = input.Version;
        var reasons = new List<string>();

        // Container
        var container = MediaCodecNames.Container(version.Container);
        var containerOk = container is not null && (profile.Containers?.Contains(container) ?? false);
        if (!containerOk)
            reasons.Add(PlaybackReasons.ContainerUnsupported);

        // Video: Codec, Profil, Level, HDR
        var video = tracks.Video;
        var videoCodec = video is null ? null : MediaCodecNames.FromProbe(MediaStreamType.Video, video.Codec);
        var sourceRange = VideoSupport.Range(version.VideoRange);
        var videoCodecOk = true;
        var tonemap = false;
        if (video is not null)
        {
            var device = videoCodec is null ? null : profile.Video?.FirstOrDefault(v => v.Codec == videoCodec);
            if (videoCodec is null)
            {
                reasons.Add(PlaybackReasons.UnknownCodec);
                videoCodecOk = false;
            }
            else if (device is null || !VideoSupport.ProfileSupported(videoCodec, video, device) || !VideoSupport.LevelSupported(videoCodec, video, device.MaxLevel))
            {
                reasons.Add(PlaybackReasons.VideoCodecUnsupported);
                videoCodecOk = false;
            }
            if (sourceRange is not null && sourceRange != VideoRanges.Sdr && !(device?.Hdr?.Contains(sourceRange) ?? false))
            {
                reasons.Add(PlaybackReasons.HdrTonemap);
                tonemap = true;
            }
        }

        // Bitrate: Profil/Anfrage und remote MaxRemoteBitrate (D39)
        var limit = context.EffectiveMaxBitrate;
        var bitrateOk = limit is not { } max || version.Bitrate is not { } bitrate || bitrate <= max;
        if (!bitrateOk)
        {
            // Remote-Grund, wenn MaxRemoteBitrate die engere Grenze ist (bei Gleichstand ebenfalls).
            var remoteLimit = context.IsRemote && context.User.MaxRemoteBitrate is > 0 ? context.User.MaxRemoteBitrate : null;
            var remote = remoteLimit is { } r && !(context.RequestedMaxBitrate is > 0 && context.RequestedMaxBitrate < r);
            reasons.Add(remote ? PlaybackReasons.RemoteBitrateLimit : PlaybackReasons.BitrateExceeded);
        }

        // Auflösung: Geräteprofil und Präferenz maxQuality
        var deviceHeight = MaxQualities.Height(profile.MaxResolution);
        var preferredHeight = MaxQualities.Height(context.Prefs.MaxQuality);
        var height = version.Height;
        string? targetResolution = height is { } h ? $"{h}p" : null;
        var resolutionOk = true;
        if (height is { } source)
        {
            if (deviceHeight is { } dh && source > dh)
                reasons.Add(PlaybackReasons.ResolutionExceeded);
            if (preferredHeight is { } ph && source > ph)
                reasons.Add(PlaybackReasons.MaxQuality);
            var cap = Min(deviceHeight, preferredHeight);
            if (cap is { } c && source > c)
            {
                resolutionOk = false;
                targetResolution = $"{c}p";
            }
        }

        // Audio: Codec und Kanäle
        var audio = tracks.Audio;
        var audioCodec = audio is null ? null : MediaCodecNames.FromProbe(MediaStreamType.Audio, audio.Codec);
        var audioOk = true;
        if (audio is not null)
        {
            var device = audioCodec is null ? null : profile.Audio?.FirstOrDefault(a => a.Codec == audioCodec);
            if (audioCodec is null)
            {
                reasons.Add(PlaybackReasons.UnknownCodec);
                audioOk = false;
            }
            else if (device is null)
            {
                reasons.Add(PlaybackReasons.AudioCodecUnsupported);
                audioOk = false;
            }
            else if (device.MaxChannels is { } maxChannels && audio.Channels is { } channels && channels > maxChannels)
            {
                reasons.Add(PlaybackReasons.AudioChannelsExceeded);
                audioOk = false;
            }
        }

        var audioNotDefault = audio is not null && DefaultAudio(tracks.Streams)?.Id != audio.Id;
        if (audioNotDefault)
            reasons.Add(PlaybackReasons.AudioTrackNotDefault);

        // Untertitel: Text geht als WebVTT nebenher, Bild nur, wenn das Gerät es selbst kann, sonst einbrennen.
        var subtitle = tracks.Subtitle;
        var burn = subtitle is not null && SubtitleFormats.IsImage(MediaCodecNames.FromProbe(MediaStreamType.Subtitle, subtitle.Codec))
            && !(profile.Subtitles?.Image ?? false);
        if (burn)
            reasons.Add(PlaybackReasons.SubtitleBurnIn);

        // Mehrere Teile (D88): nie Direct Play, verkettet über Remux oder Transcode.
        var multiPart = MediaParts.IsMultiPart(version);
        if (multiPart)
            reasons.Add(PlaybackReasons.MultiPart);
        // Video der Teile unterschiedlich (D88 Nachzug): Copy über die Liste bräche, der Decoder verträgt den Wechsel.
        var partsDiffer = MediaParts.VideoDiffers(version);
        if (partsDiffer)
            reasons.Add(PlaybackReasons.PartsDiffer);
        // Audio der Teile mit anderer Kanalzahl oder Abtastrate (D88 Nachzug 2): neu kodieren, das Video darf Copy bleiben.
        if (audio is not null && MediaParts.AudioDiffers(version, audio))
        {
            reasons.Add(PlaybackReasons.PartsDiffer);
            audioOk = false;
        }

        var forced = input.Fallback is not null;
        if (forced)
            reasons.Add(PlaybackReasons.ClientDecodeError);

        var videoOk = videoCodecOk && !tonemap && bitrateOk && resolutionOk && !burn && !partsDiffer && !forced;
        var mode = videoOk && containerOk && audioOk && !audioNotDefault && !multiPart ? PlaybackMode.DirectPlay : videoOk ? PlaybackMode.Remux : PlaybackMode.Transcode;
        string? targetAudio = audioCodec;
        int? audioChannels = audio?.Channels;
        if (!audioOk && audio is not null)
        {
            var target = AudioTarget(profile);
            targetAudio = target.Codec;
            audioChannels = Min(audio.Channels, target.MaxChannels);
        }

        return mode switch
        {
            PlaybackMode.DirectPlay => new PlaybackDecision(PlaybackMode.DirectPlay, Distinct(reasons), video?.Id, audio?.Id, subtitle?.Id, Burn: false,
                Container: container, VideoCodec: videoCodec, AudioCodec: audioCodec, MaxBitrate: version.Bitrate, Resolution: targetResolution,
                VideoCopy: true, AudioCopy: true, AudioChannels: audio?.Channels, VideoRange: sourceRange),
            PlaybackMode.Remux => new PlaybackDecision(PlaybackMode.Remux, Distinct(reasons), video?.Id, audio?.Id, subtitle?.Id, Burn: false,
                Container: MediaContainers.HlsFmp4, VideoCodec: videoCodec, AudioCodec: targetAudio, MaxBitrate: version.Bitrate,
                Resolution: targetResolution, VideoCopy: true, AudioCopy: audioOk, AudioChannels: audioChannels, VideoRange: sourceRange),
            _ => new PlaybackDecision(PlaybackMode.Transcode, Distinct(reasons), video?.Id, audio?.Id, subtitle?.Id, burn,
                Container: MediaContainers.HlsFmp4, VideoCodec: VideoTarget(context.Server, profile), AudioCodec: targetAudio,
                MaxBitrate: PlaybackLimits.Min(limit, version.Bitrate), Resolution: targetResolution, VideoCopy: false, AudioCopy: audioOk,
                AudioChannels: audioChannels, VideoRange: tonemap ? VideoRanges.Sdr : sourceRange, Fallback: input.Fallback),
        };
    }

    /// <summary>
    /// Regel „wann wird die Wahl an der Serie gemerkt“ (H-6): ausdrückliche Audiospur → ihre Sprache (bekannt), ausdrückliche
    /// Untertitelspur → <see cref="SubtitleMode.Forced"/> bei einer Forced-Spur, sonst <see cref="SubtitleMode.Always"/> und ihre Sprache,
    /// <c>subtitleOff</c> → <see cref="SubtitleMode.Off"/>. Eine Wahl, die schon gilt, schreibt nichts.
    /// </summary>
    public ShowPrefsChange? ShowPrefsFor(PlaybackDecisionInput input, PlaybackDecision decision)
    {
        ArgumentNullException.ThrowIfNull(input);
        var streams = input.Version.Files.SelectMany(f => f.Streams).ToList();
        var audio = input.AudioStreamId is { } audioId ? streams.FirstOrDefault(s => s.Id == audioId) : null;
        var subtitle = input.SubtitleStreamId is { } subtitleId ? streams.FirstOrDefault(s => s.Id == subtitleId) : null;
        var language = PlaybackLanguages.Normalize(audio?.Language);
        SubtitleMode? mode = input.SubtitleOff ? SubtitleMode.Off : subtitle is null ? null : subtitle.IsForced ? SubtitleMode.Forced : SubtitleMode.Always;
        var show = input.Context.ShowPrefs;
        if (language is not null && show?.AudioLang == language)
            language = null;
        if (mode is not null && show?.SubtitleMode == mode)
            mode = null;
        // Eine normale Untertitelspur merkt auch ihre Sprache an der Serie (D83), eine Forced-Spur nicht.
        var subtitleLang = subtitle is { IsForced: false } ? PlaybackLanguages.Normalize(subtitle.Language) : null;
        if (subtitleLang is not null && show?.SubtitleLang == subtitleLang)
            subtitleLang = null;
        return language is null && mode is null && subtitleLang is null ? null : new ShowPrefsChange(language, mode, subtitleLang);
    }

    /// <summary>Kann das Gerät diese Audiospur direkt (Codec, Kanäle)?</summary>
    public static bool AudioPlayable(DeviceProfile profile, MediaStream audio)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(audio);
        var codec = MediaCodecNames.FromProbe(MediaStreamType.Audio, audio.Codec);
        var device = codec is null ? null : profile.Audio?.FirstOrDefault(a => a.Codec == codec);
        return device is not null && !(device.MaxChannels is { } max && audio.Channels is { } channels && channels > max);
    }

    /// <summary>The audio track a player of the plain file picks: default disposition, otherwise the first by index.</summary>
    public static MediaStream? DefaultAudio(IEnumerable<MediaStream> streams) =>
        streams.Where(s => s.Type == MediaStreamType.Audio).OrderByDescending(s => s.IsDefault).ThenBy(s => s.Index).FirstOrDefault();

    private static AudioCodecProfile AudioTarget(DeviceProfile profile) =>
        AudioTargets.Select(c => profile.Audio?.FirstOrDefault(a => a.Codec == c)).FirstOrDefault(a => a is not null)
        ?? new AudioCodecProfile(AudioCodecs.Aac, 2);

    /// <summary>Erster Ziel-Codec des Servers, den das Gerät kann, sonst der erste des Servers (<c>TargetVideoCodecs</c>, B-3).</summary>
    private static string VideoTarget(TranscodeCapabilities server, DeviceProfile profile)
    {
        var targets = server.TargetVideoCodecs.Count > 0 ? server.TargetVideoCodecs : [VideoCodecs.H264];
        return targets.FirstOrDefault(t => profile.Video?.Any(v => v.Codec == t) ?? false) ?? targets[0];
    }

    private static int? Min(int? a, int? b) => (a, b) switch
    {
        ({ } x, { } y) => Math.Min(x, y),
        ({ } x, null) => x,
        (null, { } y) => y,
        _ => null,
    };

    private static List<string> Distinct(List<string> reasons) => [.. reasons.Distinct(StringComparer.Ordinal)];
}
