using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Decision;

/// <summary>Gewählte Spuren einer Entscheidung. <see cref="Streams"/>: alle Spuren der abgespielten Datei.</summary>
public sealed record SelectedTracks(MediaFile? File, IReadOnlyList<MediaStream> Streams, MediaStream? Video, MediaStream? Audio, MediaStream? Subtitle);

/// <summary>
/// Spurwahl (PLAYBACK „Spurwahl“, „Untertitel“, D81, D82): ausdrückliche Spur im Request &gt; <c>subtitleOff</c> &gt;
/// <c>UserShowPrefs</c> der Serie (auch die Untertitelsprache, D83) &gt; <c>User.PlaybackPrefs</c> &gt; Default-/erste Spur. Sprachen nur über
/// <see cref="PlaybackLanguages"/>. Alle Spuren stammen aus <see cref="MediaParts.Primary"/>: der ersten vorhandenen Datei nach
/// Pfad bzw. Teil 1 einer mehrteiligen Version (D88), wie <c>DirectFileUrlFactory</c>.
/// </summary>
public static class TrackSelection
{
    public static SelectedTracks Select(PlaybackDecisionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var file = PrimaryFile(input.Version);
        var streams = file?.Streams.OrderBy(s => s.Index).ToList() ?? [];
        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
        // Eine ausdrücklich gewählte Spur prüft DecideFlow gegen alle vorhandenen Dateien der Version.
        var all = MediaParts.SelectableStreams(input.Version);
        var audio = input.AudioStreamId is { } audioId
            ? all.FirstOrDefault(s => s.Id == audioId)
            : ChooseAudio(input, streams);
        var subtitle = input.SubtitleStreamId is { } subtitleId
            ? all.FirstOrDefault(s => s.Id == subtitleId)
            : input.SubtitleOff ? null : ChooseSubtitle(input, streams, audio);
        return new SelectedTracks(file, streams, video, audio, subtitle);
    }

    /// <summary>Die Datei der Spuren: <see cref="MediaParts.Primary"/>.</summary>
    public static MediaFile? PrimaryFile(MediaVersion version) => MediaParts.Primary(version);

    /// <summary>Wirksamer Untertitelmodus: Serie vor User, leer = <see cref="SubtitleMode.Forced"/> (normale Untertitel aus).</summary>
    public static SubtitleMode EffectiveSubtitleMode(PlaybackContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.ShowPrefs?.SubtitleMode ?? context.Prefs.SubtitleMode ?? SubtitleMode.Forced;
    }

    private static MediaStream? ChooseAudio(PlaybackDecisionInput input, List<MediaStream> streams)
    {
        var tracks = streams.Where(s => s.Type == MediaStreamType.Audio).ToList();
        if (tracks.Count == 0)
            return null;
        var language = input.Context.ShowPrefs?.AudioLang ?? input.Context.Prefs.AudioLang;
        var candidates = language is null ? [] : tracks.Where(s => PlaybackLanguages.Same(s.Language, language)).ToList();
        if (candidates.Count == 0)
        {
            // Original = Default-Spur der Datei, sonst die erste.
            return tracks.OrderByDescending(s => s.IsDefault).ThenBy(s => s.Index).First();
        }
        // Gleiche Sprache: eine Spur, die das Gerät direkt kann, vor der Default-Spur.
        return candidates
            .OrderByDescending(s => PlaybackDecider.AudioPlayable(input.Profile, s))
            .ThenByDescending(s => s.IsDefault)
            .ThenBy(s => s.Index)
            .First();
    }

    private static MediaStream? ChooseSubtitle(PlaybackDecisionInput input, List<MediaStream> streams, MediaStream? audio)
    {
        var context = input.Context;
        var mode = EffectiveSubtitleMode(context);
        if (mode == SubtitleMode.Off)
            return null;
        // Nur Spuren mit bekanntem Format, Text vor Bild (Bild erzwingt Einbrennen).
        var tracks = streams.Where(s => s.Type == MediaStreamType.Subtitle && MediaCodecNames.FromProbe(MediaStreamType.Subtitle, s.Codec) is not null)
            .OrderBy(s => SubtitleFormats.IsImage(MediaCodecNames.FromProbe(MediaStreamType.Subtitle, s.Codec)))
            .ThenByDescending(s => s.IsDefault)
            .ThenBy(s => s.Index)
            .ToList();
        if (tracks.Count == 0)
            return null;
        var audioLanguage = PlaybackLanguages.Normalize(audio?.Language);
        var wanted = context.ShowPrefs?.SubtitleLang ?? context.Prefs.SubtitleLang ?? context.UiLanguage;
        var foreign = audioLanguage is not null && wanted is not null && audioLanguage != PlaybackLanguages.Normalize(wanted);
        var full = mode == SubtitleMode.Always || (mode == SubtitleMode.ForeignAudio && foreign);
        if (full && wanted is not null)
        {
            var regular = tracks.FirstOrDefault(s => !s.IsForced && PlaybackLanguages.Same(s.Language, wanted))
                ?? tracks.FirstOrDefault(s => PlaybackLanguages.Same(s.Language, wanted));
            if (regular is not null)
                return regular;
        }
        // Forced-Subs: an, wenn die Audiosprache der UI-Sprache entspricht (PLAYBACK „Untertitel“, B-5).
        if (audioLanguage is not null && PlaybackLanguages.Same(audioLanguage, context.UiLanguage))
            return tracks.FirstOrDefault(s => s.IsForced && PlaybackLanguages.Same(s.Language, audioLanguage));
        return null;
    }
}
