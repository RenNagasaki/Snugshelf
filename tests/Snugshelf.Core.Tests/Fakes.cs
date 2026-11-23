using System.Collections.Concurrent;
using System.Security.Cryptography;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;

namespace Snugshelf.Core.Tests;

/// <summary>Test-Double für <see cref="ISessionLiveness"/> (D17): Sessions von Hand anlegen, beenden, blockieren.</summary>
public sealed class FakeSessionLiveness : ISessionLiveness
{
    private readonly ConcurrentDictionary<Guid, SessionLiveness> _sessions = new();

    public int Checks { get; private set; }

    public void Start(Guid sessionId, Guid userId) => _sessions[sessionId] = new(SessionLivenessState.Alive, userId, null);

    public void End(Guid sessionId, SessionEndReason reason) =>
        _sessions[sessionId] = _sessions[sessionId] with { State = SessionLivenessState.Ended, EndReason = reason };

    public void Block(Guid sessionId) => _sessions[sessionId] = _sessions[sessionId] with { State = SessionLivenessState.Blocked };

    public void Forget(Guid sessionId) => _sessions.TryRemove(sessionId, out _);

    public ValueTask<SessionLiveness> CheckAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        Checks++;
        return ValueTask.FromResult(_sessions.TryGetValue(sessionId, out var state) ? state : SessionLiveness.Unknown);
    }
}

/// <summary>Einfacher Schlüsselring für einen Zweck, Rotation wie <c>KeyStore</c> (48 h Überlappung oder sofort).</summary>
public sealed class FakeSigningKeys(TimeProvider time) : ISigningKeys
{
    private readonly List<SigningKey> _ring = [NewKey(time.GetUtcNow())];

    public SigningKey Current(SigningKeyPurpose purpose) => _ring[0];

    public SigningKey? Find(SigningKeyPurpose purpose, string kid) =>
        _ring.FirstOrDefault(k => k.Kid == kid && k.IsValidAt(time.GetUtcNow()));

    public IReadOnlyList<SigningKey> Valid(SigningKeyPurpose purpose) => [.. _ring.Where(k => k.IsValidAt(time.GetUtcNow()))];

    public void Rotate(KeyRotationMode mode)
    {
        var now = time.GetUtcNow();
        if (mode == KeyRotationMode.Immediate)
            _ring.Clear();
        else
            _ring[0] = _ring[0] with { RetiresAt = now + TimeSpan.FromHours(48) };
        _ring.Insert(0, NewKey(now));
    }

    private static SigningKey NewKey(DateTimeOffset now) =>
        new(Convert.ToHexString(RandomNumberGenerator.GetBytes(6)), RandomNumberGenerator.GetBytes(32), now, null);
}
