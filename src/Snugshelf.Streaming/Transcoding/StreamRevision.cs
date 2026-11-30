using System.Security.Cryptography;
using System.Text;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// The stream-relevant part of a <see cref="PlaybackDecision"/>: <see cref="DecisionKey"/> decides whether FFmpeg keeps running
/// (<see cref="TranscodeManager"/>), <see cref="Of"/> is the revision segment of every HLS URL (<see cref="MediaPaths.Stream"/>).
/// A subtitle that is not burned in goes beside the stream as WebVTT and is not part of either.
/// </summary>
public static class StreamRevision
{
    public const int Length = 12;

    public static string DecisionKey(PlaybackDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return PlaybackJson.Serialize(decision.Burn ? decision : decision with { SubtitleStreamId = null });
    }

    /// <summary>First <see cref="Length"/> lowercase hex characters of SHA-256 over <see cref="DecisionKey"/>.</summary>
    public static string Of(PlaybackDecision decision) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(DecisionKey(decision))))[..Length];

    /// <summary>
    /// The file part of <c>{rev}/{file}</c> when <c>rev</c> is the revision of <paramref name="decision"/>, otherwise
    /// <c>null</c> (an outdated URL after a decision change, or no revision at all).
    /// </summary>
    public static string? FileOf(string? path, PlaybackDecision decision)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        var slash = path.IndexOf('/', StringComparison.Ordinal);
        if (slash != Length || slash == path.Length - 1)
            return null;
        return path.AsSpan(0, slash).SequenceEqual(Of(decision)) ? path[(slash + 1)..] : null;
    }
}
