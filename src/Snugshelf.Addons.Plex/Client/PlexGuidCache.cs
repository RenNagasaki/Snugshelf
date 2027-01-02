using System.Collections.Concurrent;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>Kind, title, year and external ids per Plex metadata id (watchlist entries, D155 (h)), in memory. Holds no tokens.</summary>
internal sealed class PlexGuidCache(AddonContext context)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    public const int MaxEntries = 20_000;

    private readonly ConcurrentDictionary<string, (Entry Value, DateTimeOffset At)> _entries = new(StringComparer.Ordinal);

    internal sealed record Entry(string? Type, string? Title, int? Year, IReadOnlyList<ImportExternalId> Ids);

    public Entry? TryGet(string id) =>
        _entries.TryGetValue(id, out var hit) && context.TimeProvider.GetUtcNow() - hit.At < Lifetime ? hit.Value : null;

    public void Set(string id, Entry entry)
    {
        if (_entries.Count >= MaxEntries)
            _entries.Clear();
        _entries[id] = (entry, context.TimeProvider.GetUtcNow());
    }
}
