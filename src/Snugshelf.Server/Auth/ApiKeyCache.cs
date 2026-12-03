using System.Collections.Concurrent;

namespace Snugshelf.Server.Auth;

/// <summary>
/// What the key check needs of a known API key (D138 decision 3). <see cref="DeviceCreatedAt"/> becomes <c>iatms</c> of
/// the principal, so every <c>Device.AccessAllowed</c> check rejects a revoked key device.
/// </summary>
public sealed record ApiKeyCacheEntry(Guid KeyId, Guid UserId, Guid DeviceId, DateTimeOffset DeviceCreatedAt, long Generation, bool Deleted);

/// <summary>
/// Known API keys by hash (D138 decision 3): filled on a DB hit, never with a miss, at most <see cref="MaxEntries"/>
/// entries (no insert when full after dropping expired ones), every entry expires after <see cref="MaxAge"/>. Validity
/// itself comes from the user state per request, so a stale entry never lets a deleted key or revoked device in.
/// </summary>
public sealed class ApiKeyCache(TimeProvider time)
{
    public const int MaxEntries = 10_000;

    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (ApiKeyCacheEntry Entry, DateTimeOffset LoadedAt)> _entries = new(StringComparer.Ordinal);
    private readonly Lock _sweep = new();

    public int Count => _entries.Count;

    public bool TryGet(string hash, out ApiKeyCacheEntry entry)
    {
        ArgumentNullException.ThrowIfNull(hash);
        if (_entries.TryGetValue(hash, out var cached))
        {
            if (time.GetUtcNow() - cached.LoadedAt < MaxAge)
            {
                entry = cached.Entry;
                return true;
            }
            _entries.TryRemove(new KeyValuePair<string, (ApiKeyCacheEntry, DateTimeOffset)>(hash, cached));
        }
        entry = null!;
        return false;
    }

    /// <summary>Adds the entry of a key read from the DB; <c>false</c> when the cache is full.</summary>
    public bool Add(string hash, ApiKeyCacheEntry entry)
    {
        ArgumentNullException.ThrowIfNull(hash);
        ArgumentNullException.ThrowIfNull(entry);
        var now = time.GetUtcNow();
        if (_entries.Count >= MaxEntries && !_entries.ContainsKey(hash))
        {
            lock (_sweep)
            {
                foreach (var (key, value) in _entries)
                {
                    if (now - value.LoadedAt >= MaxAge)
                        _entries.TryRemove(new KeyValuePair<string, (ApiKeyCacheEntry, DateTimeOffset)>(key, value));
                }
                if (_entries.Count >= MaxEntries)
                    return false;
            }
        }
        _entries[hash] = (entry, now);
        return true;
    }

    /// <summary>After the commit that deleted the key.</summary>
    public void Remove(string hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        _entries.TryRemove(hash, out _);
    }
}
