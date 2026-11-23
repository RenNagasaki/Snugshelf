using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.Streaming.Tests.Sessions;

/// <summary>Regeln aktiv/ruhend, Pause, Timeout und Limits (D30, D39) ohne DB.</summary>
public sealed class SessionRulesTests
{
    private static readonly PlaybackSettings Settings = new();
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();

    [Theory]
    [InlineData(0, SessionState.Active)]
    [InlineData(120, SessionState.Active)]
    [InlineData(121, SessionState.Dormant)]
    public void Activity_older_than_active_stream_seconds_is_dormant(int seconds, SessionState expected) =>
        Assert.Equal(expected, SessionRules.StateOf(Settings, T0, null, T0.AddSeconds(seconds)));

    [Fact]
    public void A_pause_longer_than_paused_active_minutes_is_dormant_even_with_fresh_progress()
    {
        var now = T0.AddMinutes(61);
        Assert.Equal(SessionState.Dormant, SessionRules.StateOf(Settings, now, T0, now));
        Assert.Equal(SessionState.Active, SessionRules.StateOf(Settings, T0.AddMinutes(60), T0, T0.AddMinutes(60)));
        Assert.True(SessionRules.ProgressCounts(Settings, T0, T0.AddMinutes(60)));
        Assert.False(SessionRules.ProgressCounts(Settings, T0, now));
        Assert.True(SessionRules.ProgressCounts(Settings, null, now));
    }

    [Fact]
    public void Idle_after_stream_idle_hours()
    {
        Assert.False(SessionRules.IsIdle(Settings, T0, T0.AddHours(6)));
        Assert.True(SessionRules.IsIdle(Settings, T0, T0.AddHours(6).AddTicks(1)));
    }

    [Fact]
    public void Max_streams_counts_only_own_sessions_and_zero_or_empty_means_unlimited()
    {
        SessionSlot[] others = [new(Alice, PlaybackMode.DirectPlay), new(Bob, PlaybackMode.DirectPlay), new(Bob, PlaybackMode.DirectPlay)];
        Assert.False(SessionRules.Allows(Alice, PlaybackMode.DirectPlay, others, new UserLimits(1, null), null));
        Assert.True(SessionRules.Allows(Alice, PlaybackMode.DirectPlay, others, new UserLimits(2, null), null));
        Assert.True(SessionRules.Allows(Alice, PlaybackMode.DirectPlay, others, new UserLimits(0, null), null));
        Assert.True(SessionRules.Allows(Alice, PlaybackMode.DirectPlay, others, default, null));
    }

    [Fact]
    public void Transcode_limits_count_only_transcodes_and_remux_is_not_server_limited()
    {
        SessionSlot[] others = [new(Alice, PlaybackMode.Remux), new(Bob, PlaybackMode.Transcode)];
        Assert.True(SessionRules.Allows(Alice, PlaybackMode.Transcode, others, new UserLimits(null, 1), null));
        Assert.False(SessionRules.Allows(Alice, PlaybackMode.Transcode, others, default, 1));
        Assert.True(SessionRules.Allows(Alice, PlaybackMode.Remux, others, default, 1));
        Assert.False(SessionRules.Allows(Bob, PlaybackMode.Transcode, others, new UserLimits(null, 1), null));
        Assert.True(SessionRules.Allows(Alice, PlaybackMode.Transcode, others, default, 2));
    }
}
