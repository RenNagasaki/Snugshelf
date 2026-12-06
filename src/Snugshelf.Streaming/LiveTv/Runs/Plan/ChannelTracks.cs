using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The channel rules for audio and subtitles of live HLS (work package Scope 2, binding; <c>m6-stitch</c> aligns to
/// them); the audio rule itself is <see cref="ChannelAudioRule"/> (D143), shared with client stitching. Languages compare
/// through <see cref="PlaybackLanguages.Same"/>. No device-playable preference: the run transcodes every source.
/// </summary>
public static class ChannelTracks
{
    /// <summary>
    /// The audio stream <see cref="ChannelAudioRule.Choose"/> picks: the stream <paramref name="pin"/> resolves to, else among
    /// the streams in <paramref name="language"/> the default one, else the lowest index; none of that language or no rule:
    /// the default stream, else the lowest index. <c>null</c> for a source without audio.
    /// </summary>
    public static ProgramAudio? Audio(IReadOnlyList<ProgramAudio> streams, AudioPinRef? pin, string? language)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var chosen = ChannelAudioRule.Choose([.. streams.Select(s => s.Candidate)], pin, language);
        return chosen is null ? null : streams.First(s => s.Index == chosen.Index);
    }

    /// <summary>
    /// <see cref="ChannelSubtitleRule.Forced"/>: a forced stream in the language of <paramref name="audio"/> (none when
    /// that has no language). <see cref="ChannelSubtitleRule.Language"/>: a stream in <paramref name="subtitleLanguage"/>,
    /// non-forced before forced. Tie-breaks: text before image, default first, lowest index with external files after
    /// the embedded streams.
    /// </summary>
    public static ProgramSubtitle? Subtitle(IReadOnlyList<ProgramSubtitle> streams, ChannelSubtitleRule rule, string? subtitleLanguage,
        ProgramAudio? audio)
    {
        ArgumentNullException.ThrowIfNull(streams);
        IEnumerable<ProgramSubtitle> candidates = rule switch
        {
            ChannelSubtitleRule.Forced when PlaybackLanguages.Normalize(audio?.Language) is not null =>
                streams.Where(s => s.Forced && PlaybackLanguages.Same(s.Language, audio!.Language)),
            ChannelSubtitleRule.Language => streams.Where(s => PlaybackLanguages.Same(s.Language, subtitleLanguage)),
            _ => [],
        };
        return candidates.OrderBy(s => s.Forced).ThenBy(s => s.Image).ThenByDescending(s => s.Default).ThenBy(s => s.External)
            .ThenBy(s => s.Index).FirstOrDefault();
    }
}
