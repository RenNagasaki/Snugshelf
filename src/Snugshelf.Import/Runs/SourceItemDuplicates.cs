using Snugshelf.Core.Import;

namespace Snugshelf.Import.Runs;

/// <summary>
/// A source can list several items under one key (Plex: two copies of a title with the same guid in one section).
/// They are one source item: the newest copy gives the image, the earliest <c>AddedAt</c> stays, the ids are united.
/// </summary>
public static class SourceItemDuplicates
{
    public static IReadOnlyList<SourceItem> Merge(IReadOnlyList<SourceItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return [.. items.GroupBy(i => i.Key, StringComparer.Ordinal)
            .Select(g => g.Skip(1).Any() ? MergeCopies([.. g]) : g.First())];
    }

    private static SourceItem MergeCopies(List<SourceItem> copies)
    {
        var ordered = copies
            .OrderByDescending(c => c.AddedAt ?? DateTimeOffset.MinValue)
            .ThenBy(c => c.Path, StringComparer.Ordinal)
            .ToList();
        var newest = ordered[0];
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var copy in ordered)
        {
            foreach (var (provider, value) in copy.ExternalIds)
                ids.TryAdd(provider, value);
        }
        var earliest = copies.Where(c => c.AddedAt is not null).MinBy(c => c.AddedAt);
        return newest with
        {
            ExternalIds = ids,
            AddedAt = earliest?.AddedAt,
            AddedAtReliable = earliest?.AddedAtReliable ?? newest.AddedAtReliable,
        };
    }
}
