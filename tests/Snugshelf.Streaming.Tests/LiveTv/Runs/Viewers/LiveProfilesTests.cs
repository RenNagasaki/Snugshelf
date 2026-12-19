using Snugshelf.Core.Configuration;
using Snugshelf.Core.LiveTv;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.Streaming.Tests.LiveTv.Runs.Viewers;

/// <summary>
/// Profile of a live HLS tune-in (work package Scope 9): request, channel, first configured; the bitrate rule with the
/// fixed 160 kbit/s audio against the effective limit, low profile, else 409 <c>livetv.bitrate_limit</c>.
/// </summary>
public sealed class LiveProfilesTests
{
    private static readonly SnugshelfSettings Settings = new()
    {
        LiveTv =
        {
            Profiles =
            [
                new() { Key = "1080p", Width = 1920, Height = 1080, Fps = 25, VideoBitrate = 8_000_000 },
                new() { Key = "720p", Width = 1280, Height = 720, Fps = 25, VideoBitrate = 3_500_000 },
                new() { Key = "360p", Width = 640, Height = 360, Fps = 25, VideoBitrate = 800_000 },
            ],
        },
    };

    private readonly LiveProfiles _profiles = new(Settings);

    [Theory]
    [InlineData("720p", "1080p", "720p")]
    [InlineData("360p", "1080p", "360p")]
    [InlineData(null, "720p", "720p")]
    [InlineData("4k", "720p", "720p")]
    [InlineData(null, "gone", "1080p")]
    [InlineData("4k", "gone", "1080p")]
    [InlineData(null, null, "1080p")]
    [InlineData("1080P", "360p", "360p")]
    public void Request_then_channel_then_first_configured_profile(string? requested, string? channel, string expected)
    {
        var result = _profiles.Resolve(requested, channel, null, null);

        Assert.True(result.Succeeded, result.Code);
        Assert.Equal(expected, result.Value);
    }

    [Theory]
    [InlineData(8_160_000L, "1080p")]
    [InlineData(8_159_999L, "720p")]
    [InlineData(3_660_000L, "720p")]
    public void A_limit_below_video_plus_audio_takes_the_low_profile(long limit, string expected)
    {
        var result = _profiles.Resolve(null, "1080p", "720p", limit);

        Assert.Equal(expected, result.Value);
    }

    [Fact]
    public void A_limit_below_both_profiles_is_409_bitrate_limit()
    {
        var result = _profiles.Resolve(null, "1080p", "720p", 3_659_999);

        Assert.False(result.Succeeded);
        Assert.Equal((409, LiveTvErrors.BitrateLimit), (result.Status, result.Code));
    }

    [Fact]
    public void Without_a_low_profile_a_limit_below_the_primary_is_409_and_never_a_lower_unassigned_profile()
    {
        var result = _profiles.Resolve(null, "1080p", null, 1_000_000);

        Assert.Equal((409, LiveTvErrors.BitrateLimit), (result.Status, result.Code));
    }

    [Fact]
    public void An_unconfigured_low_profile_does_not_count()
    {
        var result = _profiles.Resolve(null, "1080p", "240p", 1_000_000);

        Assert.Equal((409, LiveTvErrors.BitrateLimit), (result.Status, result.Code));
    }

    [Theory]
    [InlineData(null, false, 1_000_000L, null)]
    [InlineData(null, true, 1_000_000L, 1_000_000L)]
    [InlineData(5_000_000L, false, 1_000_000L, 5_000_000L)]
    [InlineData(5_000_000L, true, 1_000_000L, 1_000_000L)]
    [InlineData(500_000L, true, 1_000_000L, 500_000L)]
    [InlineData(0L, true, 0L, null)]
    [InlineData(null, true, null, null)]
    public void The_effective_limit_takes_the_remote_limit_only_for_remote_viewers(long? requested, bool isRemote, long? maxRemote, long? expected) =>
        Assert.Equal(expected, LiveProfiles.EffectiveLimit(requested, isRemote, maxRemote));

    [Fact]
    public void Find_matches_the_key_exactly()
    {
        Assert.Equal(1280, _profiles.Find("720p")!.Width);
        Assert.Null(_profiles.Find("720P"));
        Assert.Null(_profiles.Find(null));
    }
}
