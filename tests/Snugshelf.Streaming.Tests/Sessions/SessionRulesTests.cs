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

    private static SessionSlot Normal(Guid user, PlaybackMode mode) => new(user, mode, PlaybackSessionRole.Normal);

    private static SessionSlot Live(Guid user) => new(user, PlaybackMode.Live, PlaybackSessionRole.Live);

    private static SessionSlot Timeshift(Guid user) => new(user, PlaybackMode.Transcode, PlaybackSessionRole.Live);

    private static SessionSlot Preloaded(Guid user, PlaybackMode mode) => new(user, mode, PlaybackSessionRole.Preloaded);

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
        SessionSlot[] others = [Normal(Alice, PlaybackMode.DirectPlay), Normal(Bob, PlaybackMode.DirectPlay), Normal(Bob, PlaybackMode.DirectPlay)];
        Assert.False(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), others, new UserLimits(1, null), null));
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), others, new UserLimits(2, null), null));
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), others, new UserLimits(0, null), null));
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), others, default, null));
    }

    [Fact]
    public void Transcode_limits_count_only_transcodes_and_remux_is_not_server_limited()
    {
        SessionSlot[] others = [Normal(Alice, PlaybackMode.Remux), Normal(Bob, PlaybackMode.Transcode)];
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.Transcode), others, new UserLimits(null, 1), null));
        Assert.False(SessionRules.Allows(Normal(Alice, PlaybackMode.Transcode), others, default, 1));
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.Remux), others, default, 1));
        Assert.False(SessionRules.Allows(Normal(Bob, PlaybackMode.Transcode), others, new UserLimits(null, 1), null));
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.Transcode), others, default, 2));
    }

    [Fact]
    public void Refusal_names_the_first_limit_reached_with_its_value()
    {
        SessionSlot[] others = [Normal(Alice, PlaybackMode.Transcode), Normal(Bob, PlaybackMode.Transcode)];

        Assert.Equal(new SessionLimitRefusal(SessionLimitKind.Streams, 1),
            SessionRules.Refusal(Normal(Alice, PlaybackMode.Transcode), others, new UserLimits(1, 1), 1));
        Assert.Equal(new SessionLimitRefusal(SessionLimitKind.Transcodes, 1),
            SessionRules.Refusal(Normal(Alice, PlaybackMode.Transcode), others, new UserLimits(3, 1), 1));
        Assert.Equal(new SessionLimitRefusal(SessionLimitKind.ServerTranscodes, 2),
            SessionRules.Refusal(Normal(Alice, PlaybackMode.Transcode), others, new UserLimits(3, 2), 2));
        Assert.Null(SessionRules.Refusal(Normal(Alice, PlaybackMode.Remux), others, new UserLimits(3, 1), 1));
        Assert.Null(SessionRules.Refusal(Preloaded(Alice, PlaybackMode.Transcode), others, new UserLimits(1, 1), 1));
    }

    [Fact]
    public void Preloaded_sessions_count_against_no_limit_and_are_never_refused()
    {
        SessionSlot[] others =
        [
            Normal(Alice, PlaybackMode.Transcode),
            Preloaded(Alice, PlaybackMode.Transcode),
            Preloaded(Alice, PlaybackMode.DirectPlay),
            Preloaded(Bob, PlaybackMode.Transcode),
        ];
        var oneEach = new UserLimits(1, 1);

        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), others, new UserLimits(2, null), null));
        Assert.False(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), others, new UserLimits(1, null), null));
        Assert.True(SessionRules.Allows(Normal(Bob, PlaybackMode.Transcode), others, oneEach, 2));
        Assert.False(SessionRules.Allows(Normal(Bob, PlaybackMode.Transcode), others, oneEach, 1));
        Assert.True(SessionRules.Allows(Preloaded(Alice, PlaybackMode.Transcode), others, oneEach, 1));
        Assert.True(SessionRules.Allows(Preloaded(Bob, PlaybackMode.Transcode), [Normal(Bob, PlaybackMode.Transcode)], oneEach, 1));
    }

    [Fact]
    public void Live_sessions_count_against_max_streams_only()
    {
        SessionSlot[] others = [Live(Alice), Live(Bob), Normal(Bob, PlaybackMode.Transcode)];

        Assert.False(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), others, new UserLimits(1, null), null));
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), others, new UserLimits(2, null), null));
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.Transcode), others, new UserLimits(2, 1), 2));
        Assert.False(SessionRules.Allows(Normal(Alice, PlaybackMode.Transcode), others, new UserLimits(2, 1), 1));
        Assert.False(SessionRules.Allows(Live(Alice), others, new UserLimits(1, null), null));
        Assert.True(SessionRules.Allows(Live(Alice), others, new UserLimits(2, 0), 1));
        Assert.True(SessionRules.Allows(Live(Bob), [Normal(Bob, PlaybackMode.Transcode)], new UserLimits(2, 1), 1));
        Assert.False(SessionRules.Allows(Live(Bob), [Normal(Bob, PlaybackMode.Transcode)], new UserLimits(1, 1), 1));
    }

    [Fact]
    public void A_timeshift_live_session_counts_as_a_transcode_and_a_shared_stream_viewer_does_not()
    {
        SessionSlot[] timeshift = [Timeshift(Alice)];

        Assert.False(SessionRules.Allows(Normal(Alice, PlaybackMode.Transcode), timeshift, new UserLimits(2, 1), null));
        Assert.False(SessionRules.Allows(Normal(Bob, PlaybackMode.Transcode), timeshift, default, 1));
        Assert.True(SessionRules.Allows(Normal(Bob, PlaybackMode.Transcode), timeshift, default, 2));
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.DirectPlay), timeshift, new UserLimits(2, 1), 1));
        Assert.False(SessionRules.Allows(Timeshift(Alice), [Normal(Alice, PlaybackMode.Transcode)], new UserLimits(2, 1), null));
        Assert.False(SessionRules.Allows(Timeshift(Alice), [Normal(Bob, PlaybackMode.Transcode)], default, 1));
        Assert.True(SessionRules.Allows(Timeshift(Alice), [Normal(Alice, PlaybackMode.DirectPlay)], new UserLimits(2, 1), 1));

        SessionSlot[] shared = [Live(Alice), Live(Bob)];
        Assert.True(SessionRules.Allows(Normal(Alice, PlaybackMode.Transcode), shared, new UserLimits(2, 1), 1));
        Assert.True(SessionRules.Allows(Timeshift(Alice), shared, new UserLimits(2, 1), 1));
    }

    [Theory]
    [InlineData(119, false)]
    [InlineData(120, false)]
    [InlineData(121, true)]
    public void A_preload_expires_only_after_the_preload_timeout(int seconds, bool expired) =>
        Assert.Equal(expired, SessionRules.PreloadExpired(T0, 120, T0.AddSeconds(seconds)));

    [Fact]
    public void A_preload_expires_one_tick_after_the_limit() =>
        Assert.True(SessionRules.PreloadExpired(T0, 30, T0.AddSeconds(30).AddTicks(1)));
}
