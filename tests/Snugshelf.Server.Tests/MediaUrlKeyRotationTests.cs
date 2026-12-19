using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Server.Keys;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Signierte Medien-URLs mit dem echten <see cref="KeyStore"/> (M0 T13): Nach der regulären Rotation gilt die alte
/// <c>kid</c> 48 h weiter, nach der Sofort-Rotation (<c>keys/rotate</c>, T12) sofort nicht mehr. Ein Neustart behält sie.
/// </summary>
public sealed class MediaUrlKeyRotationTests : IDisposable
{
    private static readonly Guid User = Guid.CreateVersion7();
    private static readonly Guid Image = Guid.CreateVersion7();

    private readonly string _keyDirectory = Path.Combine(Path.GetTempPath(), "snugshelf-media-keys", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero));
    private readonly OneSession _sessions = new(Guid.CreateVersion7(), User);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_keyDirectory))
            Directory.Delete(_keyDirectory, recursive: true);
    }

    private async Task<(KeyStore Store, MediaUrlSigner Signer)> LoadAsync()
    {
        var store = new KeyStore(
            DataProtectionProvider.Create(new DirectoryInfo(_keyDirectory), b => b.SetApplicationName(KeyServices.ApplicationName)),
            new InProcessJobLock(),
            _clock,
            _keyDirectory,
            NullLogger<KeyStore>.Instance);
        await store.LoadAsync(Ct);
        return (store, new MediaUrlSigner(store, _sessions, _clock));
    }

    [Fact]
    public async Task Immediate_rotation_rejects_the_old_kid_at_once_and_signs_with_the_new_one()
    {
        var (store, signer) = await LoadAsync();
        var image = signer.SignImage(User, 1, Image);
        var session = signer.SignSession(_sessions.Id, User);
        var versionBefore = signer.ImageUrlVersion(1);

        var rotated = await store.RotateAsync(KeyRotationMode.Immediate, Ct);

        Assert.Equal(MediaTokenStatus.UnknownKey, signer.VerifyImage(image, Image, 1));
        Assert.Equal(MediaTokenStatus.UnknownKey, (await signer.VerifySessionAsync(session, _sessions.Id, Ct)).Status);
        var fresh = signer.SignImage(User, 1, Image);
        Assert.Equal(rotated.MediaUrlKid, signer.ReadImageToken(fresh)?.Kid);
        Assert.Equal(MediaTokenStatus.Valid, signer.VerifyImage(fresh, Image, 1));
        Assert.NotEqual(versionBefore, signer.ImageUrlVersion(1));

        // Nach einem Neustart bleibt die alte kid verworfen, die neue gilt.
        var (_, restarted) = await LoadAsync();
        Assert.Equal(MediaTokenStatus.UnknownKey, restarted.VerifyImage(image, Image, 1));
        Assert.Equal(MediaTokenStatus.Valid, restarted.VerifyImage(fresh, Image, 1));
    }

    [Fact]
    public async Task Overlapping_rotation_keeps_the_old_kid_for_48_hours()
    {
        var (store, signer) = await LoadAsync();
        var session = signer.SignSession(_sessions.Id, User);

        await store.RotateAsync(KeyRotationMode.Overlapping, Ct);
        Assert.Equal(MediaTokenStatus.Valid, (await signer.VerifySessionAsync(session, _sessions.Id, Ct)).Status);

        _clock.Advance(KeyStore.Overlap);
        Assert.Equal(MediaTokenStatus.UnknownKey, (await signer.VerifySessionAsync(session, _sessions.Id, Ct)).Status);
    }

    /// <summary>Eine lebende Session, mehr braucht die Schlüsselprüfung nicht.</summary>
    private sealed class OneSession(Guid id, Guid userId) : ISessionLiveness
    {
        public Guid Id { get; } = id;

        public ValueTask<SessionLiveness> CheckAsync(Guid sessionId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(sessionId == Id ? new SessionLiveness(SessionLivenessState.Alive, userId, null) : SessionLiveness.Unknown);
    }
}
