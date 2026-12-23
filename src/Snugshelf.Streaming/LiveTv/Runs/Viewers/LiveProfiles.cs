using Snugshelf.Core.Configuration;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Profile of a live HLS tune-in (work package Scope 9): <c>request.profile</c> when configured, else the channel's
/// <c>ProfileKey</c> when configured, else the first configured profile. A viewer whose effective bitrate limit
/// (<see cref="PlaybackContext.EffectiveMaxBitrate"/>: the requested limit, remote also <c>MaxRemoteBitrate</c>) is below
/// the profile's video bitrate plus <see cref="AudioBitrate"/> gets the channel's <c>LowProfileKey</c> when that fits,
/// else 409 <see cref="LiveTvErrors.BitrateLimit"/>; there is no per-viewer transcode of a shared stream.
/// </summary>
public sealed class LiveProfiles(SnugshelfSettings settings)
{
    /// <summary>Fixed audio of every live profile: AAC 48 kHz stereo at 160 kbit/s.</summary>
    public const long AudioBitrate = 160_000;

    private IReadOnlyList<LiveTvProfile> Configured => settings.LiveTv.Profiles;

    /// <summary>The configured profile with this key, or <c>null</c>.</summary>
    public LiveTvProfile? Find(string? key) =>
        key is null ? null : Configured.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.Ordinal));

    /// <summary>The rule of <see cref="PlaybackContext.EffectiveMaxBitrate"/>: empty or 0 = unlimited.</summary>
    public static long? EffectiveLimit(long? requestedMaxBitrate, bool isRemote, long? maxRemoteBitrate) =>
        PlaybackLimits.Min(requestedMaxBitrate, isRemote ? maxRemoteBitrate : null);

    /// <param name="maxBitrate">The effective limit in bit/s (<see cref="EffectiveLimit"/>); <c>null</c> = unlimited.</param>
    public LiveTvResult<string> Resolve(string? requested, string? channelProfile, string? lowProfile, long? maxBitrate)
    {
        var chosen = Find(requested) ?? Find(channelProfile) ?? Configured.FirstOrDefault();
        if (chosen is null)
            return LiveTvResult<string>.Fail(409, LiveTvErrors.BitrateLimit, "No live profile is configured.", ProblemText.Of("problems.livetv.bitrate_limit.no_profile"));
        if (Fits(chosen, maxBitrate))
            return LiveTvResult<string>.Ok(chosen.Key);
        if (Find(lowProfile) is { } low && Fits(low, maxBitrate))
            return LiveTvResult<string>.Ok(low.Key);
        return LiveTvResult<string>.Fail(409, LiveTvErrors.BitrateLimit, "No channel profile fits below the bitrate limit of this viewer.");
    }

    private static bool Fits(LiveTvProfile profile, long? maxBitrate) => maxBitrate is not { } limit || profile.VideoBitrate + AudioBitrate <= limit;
}
