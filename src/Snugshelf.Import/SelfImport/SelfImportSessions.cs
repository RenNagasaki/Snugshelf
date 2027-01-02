using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Snugshelf.Import.SelfImport;

/// <summary>
/// In-memory store of the self-import (D155 (h)): open PINs per user and the source tokens after sign-in, each under a
/// random one-time id, 15 minutes. A token never goes into job parameters, the database or a log; a restart forgets it
/// (the job then fails with <c>import.sign_in_expired</c>). Starting a job moves the token to a new id the job takes once.
/// </summary>
public sealed class SelfImportSessions(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Pin> _pins = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    private sealed record Pin(Guid UserId, string SourceType, DateTimeOffset ExpiresAt);

    private sealed record Session(Guid UserId, string SourceType, string Token, DateTimeOffset ExpiresAt);

    public void AddPin(Guid userId, string sourceType, string pinId, DateTimeOffset expiresAt)
    {
        Prune();
        var limit = time.GetUtcNow() + Lifetime;
        _pins[Key(sourceType, pinId)] = new Pin(userId, sourceType, expiresAt < limit ? expiresAt : limit);
    }

    /// <summary>Does the PIN belong to the user and still run?</summary>
    public bool OwnsPin(Guid userId, string sourceType, string pinId) =>
        _pins.TryGetValue(Key(sourceType, pinId), out var pin) && pin.UserId == userId && pin.ExpiresAt > time.GetUtcNow();

    public void RemovePin(string sourceType, string pinId) => _pins.TryRemove(Key(sourceType, pinId), out _);

    /// <summary>Keeps a token for the user, returns its one-time id.</summary>
    public string AddToken(Guid userId, string sourceType, string token)
    {
        Prune();
        var id = NewId();
        _sessions[id] = new Session(userId, sourceType, token, time.GetUtcNow() + Lifetime);
        return id;
    }

    /// <summary>The token of a live session of the user, <c>null</c> when unknown, foreign or expired.</summary>
    public string? Peek(Guid userId, string sourceType, string id) =>
        _sessions.TryGetValue(id, out var session) && session.UserId == userId && session.SourceType == sourceType && session.ExpiresAt > time.GetUtcNow()
            ? session.Token
            : null;

    /// <summary>Moves the token to a new one-time id (for a job); the old id is gone. <c>null</c> like <see cref="Peek"/>.</summary>
    public string? Move(Guid userId, string sourceType, string id)
    {
        if (Peek(userId, sourceType, id) is not { } token || !_sessions.TryRemove(id, out _))
            return null;
        return AddToken(userId, sourceType, token);
    }

    public void Remove(string id) => _sessions.TryRemove(id, out _);

    private void Prune()
    {
        var now = time.GetUtcNow();
        foreach (var (key, pin) in _pins)
        {
            if (pin.ExpiresAt <= now)
                _pins.TryRemove(key, out _);
        }
        foreach (var (key, session) in _sessions)
        {
            if (session.ExpiresAt <= now)
                _sessions.TryRemove(key, out _);
        }
    }

    private static string Key(string sourceType, string pinId) => sourceType + "|" + pinId;

    private static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}
