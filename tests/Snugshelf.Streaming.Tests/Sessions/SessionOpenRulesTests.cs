using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.Streaming.Tests.Sessions;

/// <summary>Valid and invalid combinations of <see cref="SessionOpen"/> (M6 wave 0d, D-2).</summary>
public sealed class SessionOpenRulesTests
{
    private static readonly Guid From = Guid.NewGuid();

    private static PlaybackStart Start(Guid? sessionId = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new PlaybackDecision(PlaybackMode.DirectPlay, [], null, null, null, false),
            false, 0, sessionId);

    [Theory]
    [InlineData(PlaybackSessionRole.Normal, SessionReplacement.Device, true)]
    [InlineData(PlaybackSessionRole.Live, SessionReplacement.Device, true)]
    [InlineData(PlaybackSessionRole.Preloaded, SessionReplacement.Device, false)]
    [InlineData(PlaybackSessionRole.Normal, SessionReplacement.PreloadedOfDevice, false)]
    [InlineData(PlaybackSessionRole.Live, SessionReplacement.PreloadedOfDevice, false)]
    [InlineData(PlaybackSessionRole.Preloaded, SessionReplacement.PreloadedOfDevice, true)]
    [InlineData(PlaybackSessionRole.Normal, SessionReplacement.Advance, true)]
    [InlineData(PlaybackSessionRole.Live, SessionReplacement.Advance, true)]
    [InlineData(PlaybackSessionRole.Preloaded, SessionReplacement.Advance, false)]
    public void Every_role_and_policy_combination_is_valid_only_as_listed(PlaybackSessionRole role, SessionReplacement replace, bool valid)
    {
        var open = new SessionOpen(Start(), role, replace, AdvanceFrom: replace == SessionReplacement.Advance ? From : null);

        var thrown = Record.Exception(() => SessionOpenRules.Validate(open));

        if (valid)
            Assert.Null(thrown);
        else
            Assert.IsType<ArgumentException>(thrown);
    }

    [Theory]
    [InlineData(SessionReplacement.Device)]
    [InlineData(SessionReplacement.PreloadedOfDevice)]
    public void Advance_from_without_an_advance_is_refused(SessionReplacement replace)
    {
        var role = replace == SessionReplacement.Device ? PlaybackSessionRole.Normal : PlaybackSessionRole.Preloaded;
        Assert.Throws<ArgumentException>(() => SessionOpenRules.Validate(new SessionOpen(Start(), role, replace, AdvanceFrom: From)));
    }

    [Fact]
    public void An_advance_without_advance_from_is_refused() =>
        Assert.Throws<ArgumentException>(() => SessionOpenRules.Validate(new SessionOpen(Start(), PlaybackSessionRole.Live, SessionReplacement.Advance)));

    [Fact]
    public void A_start_with_a_session_id_is_refused() =>
        Assert.Throws<ArgumentException>(() => SessionOpenRules.Validate(
            new SessionOpen(Start(Guid.NewGuid()), PlaybackSessionRole.Normal, SessionReplacement.Device)));

    [Fact]
    public void A_missing_open_is_refused() =>
        Assert.Throws<ArgumentNullException>(() => SessionOpenRules.Validate(null!));
}
