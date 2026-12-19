using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.LiveTv.Stitch;

/// <summary>
/// Pure rules of client stitching (plan <c>m6-stitch</c>, D-2 and D-13): the decide window of a program, the tune-in
/// position and the channel track rules, which are exactly the rules of the live HLS run.
/// </summary>
public static class StitchRules
{
    /// <summary>Slack after <c>LiveTv:PreloadLeadSeconds</c> for a preload sent a little early (client clock, timers).</summary>
    public static readonly TimeSpan WindowSlack = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A program may be decided through its channel when it starts at the latest <paramref name="preloadLeadSeconds"/> + 30 s
    /// after <paramref name="now"/> and ended after <paramref name="now"/> minus <paramref name="streamIdleHours"/>.
    /// </summary>
    public static bool InDecideWindow(DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset now, int preloadLeadSeconds, int streamIdleHours)
    {
        var (from, until) = DecideWindow(now, preloadLeadSeconds, streamIdleHours);
        return startsAt <= until && endsAt > from;
    }

    /// <summary>
    /// The bounds of <see cref="InDecideWindow"/>: a program must end after <c>From</c> and start at or before <c>Until</c>.
    /// </summary>
    public static (DateTimeOffset From, DateTimeOffset Until) DecideWindow(DateTimeOffset now, int preloadLeadSeconds, int streamIdleHours) =>
        (now - TimeSpan.FromHours(streamIdleHours), now + TimeSpan.FromSeconds(preloadLeadSeconds) + WindowSlack);

    /// <summary>Position in the item at <paramref name="offsetMs"/> into a program that starts at <paramref name="inPointMs"/>.</summary>
    public static long TuneInPositionTicks(long inPointMs, long offsetMs) => (inPointMs + offsetMs) * TimeSpan.TicksPerMillisecond;

    /// <summary>
    /// The tracks a channel plays (D-13, D143): audio by <see cref="ChannelAudio"/> (the item's <paramref name="pin"/>, else
    /// the channel language), subtitles by <paramref name="rule"/>, see <see cref="ChannelSubtitle"/>. The viewer's
    /// preferences and UI language never take part. <paramref name="requestedAudio"/> (a track the request names) replaces
    /// the channel audio and the pin, so a <c>Forced</c> subtitle follows its language.
    /// </summary>
    public static ChannelTrackChoice ChannelTracks(IReadOnlyList<MediaStream> streams, string? audioLanguage, ChannelSubtitleRule rule,
        string? subtitleLanguage, MediaStream? requestedAudio = null, AudioPinRef? pin = null)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var audio = requestedAudio ?? ChannelAudio(streams, audioLanguage, pin);
        return new ChannelTrackChoice(audio?.Id, ChannelSubtitle(streams, audio, rule, subtitleLanguage)?.Id);
    }

    /// <summary>
    /// The embedded audio track (<c>ExternalPath</c> null) <see cref="ChannelAudioRule.Choose"/> picks: the one
    /// <paramref name="pin"/> resolves to, else of <paramref name="audioLanguage"/> default flag first, then index; else the
    /// default track, then the lowest index. <paramref name="streams"/> are the selectable streams of the version, which are
    /// those of its primary file.
    /// </summary>
    public static MediaStream? ChannelAudio(IReadOnlyList<MediaStream> streams, string? audioLanguage, AudioPinRef? pin = null)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var tracks = streams.Where(s => s.Type == MediaStreamType.Audio && s.ExternalPath is null).ToList();
        var chosen = ChannelAudioRule.Choose([.. tracks.Select(AudioCandidate.From)], pin, audioLanguage);
        return chosen is null ? null : tracks.First(s => s.Index == chosen.Index);
    }

    /// <summary>
    /// The subtitle of a channel for the chosen <paramref name="audio"/>: <c>Off</c> none; <c>Forced</c> the forced track in
    /// the audio's language (text before image, then default flag, then index); <c>Language</c> a track of
    /// <paramref name="subtitleLanguage"/> (non-forced before forced, then text before image, default flag, index). Tracks of
    /// an unknown format are never chosen; no fallback to another language.
    /// </summary>
    public static MediaStream? ChannelSubtitle(IReadOnlyList<MediaStream> streams, MediaStream? audio, ChannelSubtitleRule rule, string? subtitleLanguage)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var tracks = streams.Where(s => s.Type == MediaStreamType.Subtitle && Format(s) is not null).ToList();
        switch (rule)
        {
            case ChannelSubtitleRule.Forced:
                var audioLanguage = PlaybackLanguages.Normalize(audio?.Language);
                return audioLanguage is null
                    ? null
                    : Best(tracks.Where(s => s.IsForced && PlaybackLanguages.Same(s.Language, audioLanguage)));
            case ChannelSubtitleRule.Language:
                var language = PlaybackLanguages.Normalize(subtitleLanguage);
                return language is null
                    ? null
                    : Best(tracks.Where(s => PlaybackLanguages.Same(s.Language, language)));
            default:
                return null;
        }
    }

    private static MediaStream? Best(IEnumerable<MediaStream> tracks) =>
        tracks.OrderBy(s => s.IsForced).ThenBy(s => SubtitleFormats.IsImage(Format(s))).ThenByDescending(s => s.IsDefault).ThenBy(s => s.Index)
            .FirstOrDefault();

    private static string? Format(MediaStream stream) => MediaCodecNames.FromProbe(MediaStreamType.Subtitle, stream.Codec);
}

/// <summary>Tracks of <see cref="StitchRules.ChannelTracks"/>; <see cref="SubtitleStreamId"/> null = no subtitle.</summary>
public sealed record ChannelTrackChoice(Guid? AudioStreamId, Guid? SubtitleStreamId);
