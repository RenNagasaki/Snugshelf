using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;

namespace Snugshelf.Core.Tests;

/// <summary>
/// Signierte Medien-URLs (M0 T13, ARCHITECTURE §7, D17): Signatur, fremde Ressource, fremder User, Generation,
/// Bildfenster und <c>kid</c> nach einer Rotation. Die Rotation mit dem echten <c>KeyStore</c> prüft Server.Tests.
/// </summary>
public sealed class MediaUrlSignerTests
{
    /// <summary>Mitten in einem Fenster (UTC), damit „+ 1 Tag" sicher im nächsten liegt.</summary>
    private static readonly DateTimeOffset Start = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid UserA = Guid.CreateVersion7();
    private static readonly Guid UserB = Guid.CreateVersion7();
    private static readonly Guid Image = Guid.CreateVersion7();

    private readonly FakeTimeProvider _clock = new(Start);
    private readonly FakeSessionLiveness _sessions = new();
    private readonly FakeSigningKeys _keys;
    private readonly MediaUrlSigner _signer;

    public MediaUrlSignerTests()
    {
        _keys = new FakeSigningKeys(_clock);
        _signer = new MediaUrlSigner(_keys, _sessions, _clock);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Guid StartSession(Guid userId)
    {
        var id = Guid.CreateVersion7();
        _sessions.Start(id, userId);
        return id;
    }

    private static string Tamper(string token) =>
        token[..^2] + (token[^2] == 'A' ? 'B' : 'A') + token[^1];

    // ---------- Session-Token ----------

    [Fact]
    public async Task Session_token_is_valid_while_the_session_lives_and_carries_no_expiry()
    {
        var session = StartSession(UserA);
        var token = _signer.SignSession(session, UserA);

        _clock.Advance(TimeSpan.FromDays(30));
        var result = await _signer.VerifySessionAsync(token, session, Ct);

        Assert.Equal(MediaTokenStatus.Valid, result.Status);
        Assert.Equal(session, result.SessionId);
        Assert.Equal(UserA, result.UserId);
        Assert.DoesNotContain(UserA.ToString("N"), token, StringComparison.Ordinal);
        Assert.StartsWith($"s1.{session:N}.{_keys.Current(SigningKeyPurpose.MediaUrl).Kid}.", token, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("s1")]
    [InlineData("s1...")]
    [InlineData("i1.00000000000000000000000000000000.1.kid.AAAA")]
    [InlineData("s1.not-a-guid.kid.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Malformed_session_token_is_invalid_without_asking_the_session(string token)
    {
        var result = await _signer.VerifySessionAsync(token, null, Ct);

        Assert.Equal(MediaTokenStatus.Invalid, result.Status);
        Assert.Equal(0, _sessions.Checks);
    }

    [Fact]
    public async Task Tampered_session_signature_is_invalid()
    {
        var session = StartSession(UserA);
        var token = Tamper(_signer.SignSession(session, UserA));

        Assert.Equal(MediaTokenStatus.Invalid, (await _signer.VerifySessionAsync(token, session, Ct)).Status);
    }

    [Fact]
    public async Task Session_token_on_the_path_of_another_session_is_invalid()
    {
        var mine = StartSession(UserA);
        var other = StartSession(UserA);
        var token = _signer.SignSession(mine, UserA);

        Assert.Equal(MediaTokenStatus.Invalid, (await _signer.VerifySessionAsync(token, other, Ct)).Status);
    }

    [Fact]
    public async Task Session_id_swapped_into_a_foreign_token_is_invalid()
    {
        var mine = StartSession(UserA);
        var foreign = StartSession(UserB);
        var parts = _signer.SignSession(mine, UserA).Split('.');
        var forged = string.Join('.', parts[0], foreign.ToString("N"), parts[2], parts[3]);

        Assert.Equal(MediaTokenStatus.Invalid, (await _signer.VerifySessionAsync(forged, foreign, Ct)).Status);
    }

    [Fact]
    public async Task Session_token_signed_for_another_user_than_the_session_owner_is_invalid()
    {
        var session = StartSession(UserB);
        var token = _signer.SignSession(session, UserA);

        Assert.Equal(MediaTokenStatus.Invalid, (await _signer.VerifySessionAsync(token, session, Ct)).Status);
    }

    [Theory]
    [InlineData(SessionEndReason.Stopped)]
    [InlineData(SessionEndReason.Timeout)]
    [InlineData(SessionEndReason.Replaced)]
    [InlineData(SessionEndReason.Revoked)]
    public async Task Ended_session_rejects_its_token_with_the_reason(SessionEndReason reason)
    {
        var session = StartSession(UserA);
        var token = _signer.SignSession(session, UserA);
        _sessions.End(session, reason);

        var result = await _signer.VerifySessionAsync(token, session, Ct);

        Assert.Equal(MediaTokenStatus.SessionEnded, result.Status);
        Assert.Equal(reason, result.EndReason);
    }

    [Fact]
    public async Task Blocked_and_unknown_sessions_are_reported_separately()
    {
        var blocked = StartSession(UserA);
        var gone = StartSession(UserA);
        var blockedToken = _signer.SignSession(blocked, UserA);
        var goneToken = _signer.SignSession(gone, UserA);
        _sessions.Block(blocked);
        _sessions.Forget(gone);

        Assert.Equal(MediaTokenStatus.SessionBlocked, (await _signer.VerifySessionAsync(blockedToken, null, Ct)).Status);
        Assert.Equal(MediaTokenStatus.SessionUnknown, (await _signer.VerifySessionAsync(goneToken, null, Ct)).Status);
    }

    [Fact]
    public async Task Session_token_keeps_working_across_an_overlapping_rotation_but_not_an_immediate_one()
    {
        var session = StartSession(UserA);
        var token = _signer.SignSession(session, UserA);

        _keys.Rotate(KeyRotationMode.Overlapping);
        Assert.Equal(MediaTokenStatus.Valid, (await _signer.VerifySessionAsync(token, session, Ct)).Status);

        _keys.Rotate(KeyRotationMode.Immediate);
        Assert.Equal(MediaTokenStatus.UnknownKey, (await _signer.VerifySessionAsync(token, session, Ct)).Status);

        // Gleiche Session, frisch signiert (decide mit sessionId nach keys/rotate mit revokeLogins=false).
        Assert.Equal(MediaTokenStatus.Valid, (await _signer.VerifySessionAsync(_signer.SignSession(session, UserA), session, Ct)).Status);
    }

    // ---------- Bild-Token ----------

    [Fact]
    public void Image_token_is_valid_for_its_image_user_and_generation()
    {
        var token = _signer.SignImage(UserA, 3, Image);

        Assert.Equal(MediaTokenStatus.Valid, _signer.VerifyImage(token, Image, 3));
        var info = _signer.ReadImageToken(token);
        Assert.NotNull(info);
        Assert.Equal(UserA, info.UserId);
        Assert.Equal(_keys.Current(SigningKeyPurpose.MediaUrl).Kid, info.Kid);
        Assert.DoesNotContain(Image.ToString("N"), token, StringComparison.Ordinal);
    }

    [Fact]
    public void Image_token_for_another_image_is_invalid()
    {
        var token = _signer.SignImage(UserA, 3, Image);

        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(token, Guid.CreateVersion7(), 3));
    }

    [Fact]
    public void Image_token_with_a_swapped_user_is_invalid()
    {
        var parts = _signer.SignImage(UserA, 3, Image).Split('.');
        var forged = string.Join('.', parts[0], UserB.ToString("N"), parts[2], parts[3], parts[4]);

        Assert.Equal(UserB, _signer.ReadImageToken(forged)?.UserId);
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(forged, Image, 3));
    }

    [Fact]
    public void Raised_generation_invalidates_image_token_and_a_new_one_works()
    {
        var token = _signer.SignImage(UserA, 3, Image);

        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(token, Image, 4));
        Assert.Equal(MediaTokenStatus.Valid, _signer.VerifyImage(_signer.SignImage(UserA, 4, Image), Image, 4));
    }

    [Fact]
    public void Tampered_or_malformed_image_token_is_invalid()
    {
        var token = _signer.SignImage(UserA, 3, Image);
        var parts = token.Split('.');

        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(Tamper(token), Image, 3));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(string.Join('.', parts[0], parts[1], "-1", parts[3], parts[4]), Image, 3));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(token + ".x", Image, 3));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(null, Image, 3));
        Assert.Null(_signer.ReadImageToken("s1.x.y.z"));
    }

    [Fact]
    public void Image_window_changing_the_window_number_breaks_the_signature()
    {
        var parts = _signer.SignImage(UserA, 3, Image).Split('.');
        var later = long.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) + 1;
        var forged = string.Join('.', parts[0], parts[1], later.ToString(System.Globalization.CultureInfo.InvariantCulture), parts[3], parts[4]);

        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(forged, Image, 3));
    }

    [Fact]
    public void Image_url_stays_the_same_within_a_window()
    {
        var token = _signer.SignImage(UserA, 3, Image);
        _clock.Advance(TimeSpan.FromHours(11));

        Assert.Equal(token, _signer.SignImage(UserA, 3, Image));
    }

    [Fact]
    public void Image_token_issued_in_window_n_lives_until_the_end_of_window_n_plus_1()
    {
        // Spät im Fenster N ausgestellt: knapp 24 h und 1 Minute gültig.
        _clock.Advance(TimeSpan.FromHours(11) + TimeSpan.FromMinutes(59));
        var token = _signer.SignImage(UserA, 3, Image);
        var info = _signer.ReadImageToken(token)!;
        var endOfNextWindow = new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(endOfNextWindow, info.ExpiresAt);

        _clock.SetUtcNow(endOfNextWindow - TimeSpan.FromTicks(1));
        Assert.Equal(MediaTokenStatus.Valid, _signer.VerifyImage(token, Image, 3));
        Assert.NotEqual(token, _signer.SignImage(UserA, 3, Image));

        _clock.SetUtcNow(endOfNextWindow);
        Assert.Equal(MediaTokenStatus.Expired, _signer.VerifyImage(token, Image, 3));
    }

    [Fact]
    public void Image_token_keeps_working_across_an_overlapping_rotation_but_not_an_immediate_one()
    {
        var token = _signer.SignImage(UserA, 3, Image);

        _keys.Rotate(KeyRotationMode.Overlapping);
        Assert.Equal(MediaTokenStatus.Valid, _signer.VerifyImage(token, Image, 3));
        Assert.NotEqual(token, _signer.SignImage(UserA, 3, Image));

        _keys.Rotate(KeyRotationMode.Immediate);
        Assert.Equal(MediaTokenStatus.UnknownKey, _signer.VerifyImage(token, Image, 3));
    }

    [Fact]
    public void Image_url_version_changes_with_window_generation_and_kid()
    {
        var before = _signer.ImageUrlVersion(3);

        Assert.Equal(before, _signer.ImageUrlVersion(3));
        Assert.NotEqual(before, _signer.ImageUrlVersion(4));

        _clock.Advance(TimeSpan.FromHours(12));
        var nextWindow = _signer.ImageUrlVersion(3);
        Assert.NotEqual(before, nextWindow);

        _keys.Rotate(KeyRotationMode.Overlapping);
        Assert.NotEqual(nextWindow, _signer.ImageUrlVersion(3));
    }
    [Fact]
    public void Image_token_signs_the_same_data_as_before_provider_images()
    {
        // Tokens, die vor D120 ausgestellt wurden, müssen nach dem Umbau gültig bleiben: die signierten Daten sind festgeschrieben.
        var token = _signer.SignImage(UserA, 3, Image);
        var parts = token.Split('.');
        var key = _keys.Current(SigningKeyPurpose.MediaUrl);
        var data = $"snugshelf/st/image/v1|{UserA:N}|3|{Image:N}|{parts[2]}";
        var expected = System.Buffers.Text.Base64Url.EncodeToString(
            System.Security.Cryptography.HMACSHA256.HashData(key.Material.Span, System.Text.Encoding.UTF8.GetBytes(data)));

        Assert.Equal(expected, parts[4]);
    }

    // ---------- Bilder eines Anbieters (D120) ----------

    [Fact]
    public void Provider_image_token_is_valid_only_for_its_reference_user_and_generation()
    {
        var token = _signer.SignProviderImage(UserA, 3, "tmdb:/abc.jpg");

        Assert.Equal(MediaTokenStatus.Valid, _signer.VerifyProviderImage(token, "tmdb:/abc.jpg", 3));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyProviderImage(token, "tmdb:/other.jpg", 3));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyProviderImage(token, "tmdb:/abc.jpg", 4));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyProviderImage(Tamper(token), "tmdb:/abc.jpg", 3));
        Assert.Equal(UserA, _signer.ReadImageToken(token)?.UserId);
    }

    [Fact]
    public void Provider_and_item_image_tokens_do_not_stand_in_for_each_other()
    {
        var reference = $"{Image:N}";

        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyImage(_signer.SignProviderImage(UserA, 3, reference), Image, 3));
        Assert.Equal(MediaTokenStatus.Invalid, _signer.VerifyProviderImage(_signer.SignImage(UserA, 3, Image), reference, 3));
    }

    [Fact]
    public void Provider_image_token_expires_with_the_image_window()
    {
        var token = _signer.SignProviderImage(UserA, 3, "tmdb:/abc.jpg");

        _clock.Advance(TimeSpan.FromHours(36) - TimeSpan.FromTicks(1));
        Assert.Equal(MediaTokenStatus.Valid, _signer.VerifyProviderImage(token, "tmdb:/abc.jpg", 3));
        _clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(MediaTokenStatus.Expired, _signer.VerifyProviderImage(token, "tmdb:/abc.jpg", 3));
    }
}
