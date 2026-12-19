using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Core.LiveTv;

/// <summary>An embedded audio stream of the primary file of the version that plays (input of <see cref="ChannelAudioRule"/>).</summary>
public sealed record AudioCandidate(int Index, string? Language, string? Title, int? Channels, bool IsDefault)
{
    public static AudioCandidate From(MediaStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new(stream.Index, stream.Language, stream.Title, stream.Channels, stream.IsDefault);
    }
}

/// <summary>
/// The stored part of a <see cref="ChannelAudioPin"/> the rule reads. <see cref="Language"/> and <see cref="Title"/> are in
/// their stored form (<see cref="ChannelAudioRule.PinLanguage"/>, <see cref="ChannelAudioRule.PinTitle"/>).
/// </summary>
public sealed record AudioPinRef(int StreamIndex, string? Language, string? Title, int? Channels)
{
    public static AudioPinRef From(ChannelAudioPin pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        return new(pin.StreamIndex, pin.Language, pin.Title, pin.Channels);
    }

    /// <summary>The pin a channel editor sets on <paramref name="stream"/>.</summary>
    public static AudioPinRef Of(AudioCandidate stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new(stream.Index, ChannelAudioRule.PinLanguage(stream.Language), ChannelAudioRule.PinTitle(stream.Title), stream.Channels);
    }
}

/// <summary>
/// The one audio rule of a channel (D143), used by live HLS and client stitching alike; a track a stitch <c>decide</c>
/// request names is applied by the caller before this rule. Pure, no I/O.
/// </summary>
public static class ChannelAudioRule
{
    /// <summary>
    /// The pin of the item when it resolves (<see cref="Resolve"/>); else the channel rule: among the candidates in
    /// <paramref name="channelLanguage"/> the default one, else the lowest index; none of that language or no rule: the
    /// default one, else the lowest index. <c>null</c> without candidates.
    /// </summary>
    public static AudioCandidate? Choose(IReadOnlyList<AudioCandidate> candidates, AudioPinRef? pin, string? channelLanguage)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (pin is not null && Resolve(candidates, pin) is { } pinned)
            return pinned;
        var matching = candidates.Where(c => PlaybackLanguages.Same(c.Language, channelLanguage)).ToList();
        var pool = matching.Count > 0 ? matching : candidates;
        return pool.OrderByDescending(c => c.IsDefault).ThenBy(c => c.Index).FirstOrDefault();
    }

    /// <summary>
    /// The candidate a pin names: the one at <see cref="AudioPinRef.StreamIndex"/> when its language, title and channels
    /// equal the pin's (null equals null); else the only candidate equal to the pin in those three; else <c>null</c> (the
    /// pin is ignored).
    /// </summary>
    public static AudioCandidate? Resolve(IReadOnlyList<AudioCandidate> candidates, AudioPinRef pin)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(pin);
        var atIndex = candidates.FirstOrDefault(c => c.Index == pin.StreamIndex);
        if (atIndex is not null && Describes(pin, atIndex))
            return atIndex;
        var equal = candidates.Where(c => Describes(pin, c)).Take(2).ToList();
        return equal.Count == 1 ? equal[0] : null;
    }

    /// <summary>The embedded audio streams of the primary file of <paramref name="version"/> (files and streams loaded), by index.</summary>
    public static IReadOnlyList<MediaStream> Streams(MediaVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return [.. (MediaParts.Primary(version)?.Streams ?? [])
            .Where(s => s.Type == MediaStreamType.Audio && s.ExternalPath is null)
            .OrderBy(s => s.Index)];
    }

    /// <summary><see cref="Streams"/> as candidates of the rule.</summary>
    public static IReadOnlyList<AudioCandidate> Candidates(MediaVersion version) => [.. Streams(version).Select(AudioCandidate.From)];

    /// <summary>Stored form of a pin language: <see cref="PlaybackLanguages.Normalize"/>, unknown = <c>null</c>.</summary>
    public static string? PinLanguage(string? language) => PlaybackLanguages.Normalize(language);

    /// <summary>Stored form of a pin title: trimmed, empty = <c>null</c>, cut to <see cref="ChannelAudioPin.MaxTitleLength"/>.</summary>
    public static string? PinTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;
        var trimmed = title.Trim();
        return trimmed.Length > ChannelAudioPin.MaxTitleLength ? trimmed[..ChannelAudioPin.MaxTitleLength] : trimmed;
    }

    private static bool Describes(AudioPinRef pin, AudioCandidate candidate) =>
        string.Equals(PinLanguage(pin.Language), PinLanguage(candidate.Language), StringComparison.Ordinal)
        && string.Equals(PinTitle(pin.Title), PinTitle(candidate.Title), StringComparison.Ordinal)
        && pin.Channels == candidate.Channels;
}
