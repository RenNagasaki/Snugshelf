using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Security;

namespace Snugshelf.Core.Tests;

/// <summary>
/// Viewer token <c>l1</c> of live HLS (LIVE_TV "Stream URL forms", plan <c>m6-livehls</c> D-8): format, MAC over viewer
/// and user, key lookup. Liveness of the viewer's session is the filter's check and not part of these tests.
/// </summary>
public sealed class MediaUrlViewerTokenTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid Viewer = Guid.Parse("0193a000-0000-7000-8000-0000000000a1");
    private static readonly Guid OtherViewer = Guid.Parse("0193a000-0000-7000-8000-0000000000a2");
    private static readonly Guid UserA = Guid.Parse("0193a000-0000-7000-8000-0000000000b1");
    private static readonly Guid UserB = Guid.Parse("0193a000-0000-7000-8000-0000000000b2");

    private readonly FakeTimeProvider _clock = new(Start);
    private readonly FakeSessionLiveness _sessions = new();
    private readonly FakeSigningKeys _keys;
    private readonly MediaUrlSigner _signer;

    public MediaUrlViewerTokenTests()
    {
        _keys = new FakeSigningKeys(_clock);
        _signer = new MediaUrlSigner(_keys, _sessions, _clock);
    }

    [Fact]
    public void A_signed_token_reads_back_its_viewer_and_key_and_verifies_for_its_user_without_expiry()
    {
        var kid = _keys.Current(SigningKeyPurpose.MediaUrl).Kid;
        var token = _signer.SignViewer(Viewer, UserA);

        _clock.Advance(TimeSpan.FromDays(30));

        Assert.StartsWith($"l1.{Viewer:N}.{kid}.", token, StringComparison.Ordinal);
        Assert.Equal(4, token.Split('.').Length);
        Assert.DoesNotContain(UserA.ToString("N"), token, StringComparison.Ordinal);
        Assert.Equal(new ViewerTokenInfo(Viewer, kid), _signer.ReadViewerToken(token));
        Assert.Equal(MediaTokenStatus.Valid, _signer.VerifyViewer(token, UserA));
        Assert.Equal(0, _sessions.Checks);
    }

    [Fact]
    public void A_token_signed_for_another_user_is_invalid()
    {
        var token = _signer.SignViewer(Viewer, UserA);

        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyViewer(token, UserB));
    }

    [Fact]
    public void Another_viewer_id_with_the_same_mac_is_invalid()
    {
        var token = _signer.SignViewer(Viewer, UserA);
        var swapped = token.Replace(Viewer.ToString("N"), OtherViewer.ToString("N"), StringComparison.Ordinal);

        Assert.Equal(new ViewerTokenInfo(OtherViewer, _keys.Current(SigningKeyPurpose.MediaUrl).Kid), _signer.ReadViewerToken(swapped));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyViewer(swapped, UserA));
    }

    [Fact]
    public void A_changed_mac_is_invalid()
    {
        var token = _signer.SignViewer(Viewer, UserA);
        var tampered = token[..^2] + (token[^2] == 'A' ? 'B' : 'A') + token[^1];

        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyViewer(tampered, UserA));
    }

    [Fact]
    public void An_unknown_kid_is_an_unknown_key_after_an_immediate_rotation_but_valid_while_the_key_overlaps()
    {
        var token = _signer.SignViewer(Viewer, UserA);

        _keys.Rotate(KeyRotationMode.Overlapping);
        var overlapping = _signer.VerifyViewer(token, UserA);
        _keys.Rotate(KeyRotationMode.Immediate);
        var afterImmediate = _signer.VerifyViewer(token, UserA);

        Assert.Equal(MediaTokenStatus.Valid, overlapping);
        Assert.Equal(MediaTokenStatus.UnknownKey, afterImmediate);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("l1")]
    [InlineData("l1...")]
    [InlineData("l1.not-a-guid.kid.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("l1.0193a00000007000800000000000a1.kid.AAAA")]
    [InlineData("l1.0193a00000007000800000000000a1.kid.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA.extra")]
    public void A_malformed_token_cannot_be_read_and_is_invalid(string? token)
    {
        Assert.Null(_signer.ReadViewerToken(token));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyViewer(token, UserA));
    }

    [Fact]
    public void A_session_or_image_token_is_not_a_viewer_token_and_a_viewer_token_is_no_session_token()
    {
        var viewer = _signer.SignViewer(Viewer, UserA);
        var session = _signer.SignSession(Viewer, UserA);
        var withSessionPrefix = "s1" + viewer[2..];

        Assert.Null(_signer.ReadViewerToken(session));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyViewer(session, UserA));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyViewer(withSessionPrefix, UserA));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyViewer("L1" + viewer[2..], UserA));
    }

    [Fact]
    public void An_overlong_token_is_rejected_before_it_is_split()
    {
        var token = _signer.SignViewer(Viewer, UserA);
        var overlong = token + new string('A', 161 - token.Length);

        Assert.Equal(161, overlong.Length);
        Assert.Null(_signer.ReadViewerToken(overlong));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyViewer(overlong, UserA));
    }
}
