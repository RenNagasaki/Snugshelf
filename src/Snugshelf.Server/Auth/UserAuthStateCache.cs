using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Server.Auth;

/// <summary>
/// Prüfung jedes Access-Tokens gegen den Stand des Users (ARCHITECTURE §7, D45, D56): Generation, Sperre und das
/// Device samt <c>AccessRevokedAt</c>. Eine Instanz im Speicher (D26), gefüllt bei einem Fehltreffer, nie vorab.
/// Jede Änderung verwirft den Eintrag nach dem Commit (<see cref="Invalidate"/>), nie davor.
/// </summary>
public interface IUserAuthStateCache
{
    Task<bool> IsValidAsync(AccessTokenClaims claims, CancellationToken cancellationToken);

    /// <summary>
    /// API key check (D138 decision 3): the key generation equals the user's, the user is neither disabled nor system and
    /// the key device is known and was never revoked.
    /// </summary>
    Task<bool> IsApiKeyValidAsync(Guid userId, Guid deviceId, long keyGeneration, CancellationToken cancellationToken);

    /// <summary>Nach dem Commit einer Änderung an Generation, Sperre, Rolle, Devices oder beim Löschen des Users.</summary>
    void Invalidate(Guid userId);

    /// <summary>Nach dem Commit von Massen-Änderungen (<c>keys/rotate</c> mit <c>revokeLogins</c>, T12).</summary>
    void Clear();
}

/// <summary>Stand eines Users im Cache. <see cref="Devices"/>: DeviceId → <c>AccessRevokedAt</c>.</summary>
public sealed record UserAuthState(long Generation, bool Disabled, bool IsSystem, IReadOnlyDictionary<Guid, DateTimeOffset?> Devices, DateTimeOffset LoadedAt);

/// <summary>Test-Hook: läuft nach jedem Lesen aus der DB, vor dem Schreiben in den Cache (Wettlauf mit einer Sperre).</summary>
public sealed class UserAuthStateCacheHooks
{
    public Func<Guid, CancellationToken, Task>? AfterLoad { get; set; }
}

public sealed class UserAuthStateCache(IServiceProvider services, TimeProvider time, UserAuthStateCacheHooks hooks) : IUserAuthStateCache
{
    /// <summary>Sicherheitsnetz: Jeder Eintrag verfällt nach dieser Zeit.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    /// <summary>So oft wird nachgelesen, wenn während des Lesens verworfen wurde.</summary>
    private const int MaxLoadAttempts = 3;

    private readonly ConcurrentDictionary<Guid, UserAuthState> _entries = new();
    private readonly ConcurrentDictionary<Guid, long> _counters = new();
    private readonly Lock _sync = new();
    private long _epoch;

    public async Task<bool> IsValidAsync(AccessTokenClaims claims, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var state = await GetAsync(claims.UserId, reload: false, cancellationToken).ConfigureAwait(false);
        // Ein höheres gen im Token (gerade erhöht, Eintrag noch alt) oder ein unbekanntes Device (gerade angemeldet)
        // führen zu einem Nachlesen statt einer Ablehnung.
        if (state is not null && (claims.Generation > state.Generation || !state.Devices.ContainsKey(claims.DeviceId)))
        {
            state = await GetAsync(claims.UserId, reload: true, cancellationToken).ConfigureAwait(false);
        }
        if (state is null || state.Disabled || state.IsSystem || state.Generation != claims.Generation)
            return false;
        if (!state.Devices.TryGetValue(claims.DeviceId, out var revokedAt))
            return false;
        return Device.AccessAllowed(revokedAt, claims.IssuedAtMs);
    }

    public async Task<bool> IsApiKeyValidAsync(Guid userId, Guid deviceId, long keyGeneration, CancellationToken cancellationToken)
    {
        var state = await GetAsync(userId, reload: false, cancellationToken).ConfigureAwait(false);
        if (state is not null && (keyGeneration > state.Generation || !state.Devices.ContainsKey(deviceId)))
            state = await GetAsync(userId, reload: true, cancellationToken).ConfigureAwait(false);
        // Deletion is checked by the caller from the key row; here it is the user and device state.
        return state is not null
            && state.Devices.TryGetValue(deviceId, out var revokedAt)
            && ApiKey.IsValid(deletedAt: null, keyGeneration, state.Generation, state.Disabled, state.IsSystem, revokedAt);
    }

    public void Invalidate(Guid userId)
    {
        lock (_sync)
        {
            _counters.AddOrUpdate(userId, 1, (_, c) => c + 1);
            _entries.TryRemove(userId, out _);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _epoch++;
            _entries.Clear();
        }
    }

    internal int Count => _entries.Count;

    private async Task<UserAuthState?> GetAsync(Guid userId, bool reload, CancellationToken cancellationToken)
    {
        if (!reload && _entries.TryGetValue(userId, out var cached) && time.GetUtcNow() - cached.LoadedAt < MaxAge)
            return cached;

        UserAuthState? state = null;
        for (var attempt = 0; attempt < MaxLoadAttempts; attempt++)
        {
            // Zählerstand VOR dem Lesen merken: Verwirft eine Änderung dazwischen, wird nicht geschrieben (D45).
            var before = Snapshot(userId);
            state = await LoadAsync(userId, cancellationToken).ConfigureAwait(false);
            if (hooks.AfterLoad is { } afterLoad)
                await afterLoad(userId, cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                if (Snapshot(userId) != before)
                    continue;
                if (state is null)
                    _entries.TryRemove(userId, out _);
                else
                    _entries[userId] = state;
                return state;
            }
        }
        // Dauernd verworfen: Der zuletzt gelesene Stand ist neuer als jede Änderung davor, aber nicht im Cache.
        return state;
    }

    private (long Counter, long Epoch) Snapshot(Guid userId) =>
        (_counters.TryGetValue(userId, out var counter) ? counter : 0, Interlocked.Read(ref _epoch));

    private async Task<UserAuthState?> LoadAsync(Guid userId, CancellationToken cancellationToken)
    {
        // DB erst beim Aufruf auflösen: Der OpenAPI-Export baut die Dienste ohne gültige Einstellungen.
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var loadedAt = time.GetUtcNow();
        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.TokenGeneration, u.Disabled, u.IsSystem })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null)
            return null;
        var devices = await db.Devices.AsNoTracking()
            .Where(d => d.UserId == userId)
            .Select(d => new { d.Id, d.AccessRevokedAt })
            .ToDictionaryAsync(d => d.Id, d => d.AccessRevokedAt, cancellationToken).ConfigureAwait(false);
        return new UserAuthState(user.TokenGeneration, user.Disabled, user.IsSystem, devices, loadedAt);
    }
}
