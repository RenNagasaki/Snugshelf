using System.Collections.Concurrent;

namespace Snugshelf.Metadata.Images;

/// <summary>
/// Images passed through from TMDB, bounded by bytes: an entry above <paramref name="maxEntryBytes"/> is not kept, and an entry
/// that would cross <paramref name="maxBytes"/> first drops the expired ones, then everything.
/// </summary>
internal sealed class TmdbImageCache(long maxBytes, long maxEntryBytes)
{
    public const long DefaultMaxBytes = 32L * 1024 * 1024;
    public const long DefaultMaxEntryBytes = 4L * 1024 * 1024;

    private readonly ConcurrentDictionary<string, CandidatePoster> _entries = new(StringComparer.Ordinal);
    private readonly Lock _write = new();
    private long _bytes;

    public TmdbImageCache()
        : this(DefaultMaxBytes, DefaultMaxEntryBytes)
    {
    }

    public long Bytes => Interlocked.Read(ref _bytes);

    public int Count => _entries.Count;

    public CandidatePoster? Get(string key, DateTimeOffset now)
    {
        if (!_entries.TryGetValue(key, out var entry))
            return null;
        if (entry.ExpiresAt > now)
            return entry;
        lock (_write)
            Remove(key, entry);
        return null;
    }

    public void Add(string key, CandidatePoster entry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var size = entry.Bytes.LongLength;
        if (size > maxEntryBytes || size > maxBytes)
            return;
        lock (_write)
        {
            if (_entries.TryGetValue(key, out var old))
                Remove(key, old);
            if (Bytes + size > maxBytes)
            {
                foreach (var (expiredKey, expired) in _entries.Where(e => e.Value.ExpiresAt <= now).ToList())
                    Remove(expiredKey, expired);
            }
            if (Bytes + size > maxBytes)
            {
                foreach (var (anyKey, any) in _entries.ToList())
                    Remove(anyKey, any);
            }
            if (_entries.TryAdd(key, entry))
                Interlocked.Add(ref _bytes, size);
        }
    }

    private void Remove(string key, CandidatePoster entry)
    {
        if (_entries.TryRemove(new KeyValuePair<string, CandidatePoster>(key, entry)))
            Interlocked.Add(ref _bytes, -entry.Bytes.LongLength);
    }
}
