using Snugshelf.Core.Entities;

namespace Snugshelf.Scanning.Clips;

/// <summary>What <see cref="ClipTagSync.Plan"/> changes on the tag rows of one clip.</summary>
public sealed record ClipTagChanges(
    IReadOnlyList<(string Tag, ClipTagSource Source)> Add,
    IReadOnlyList<(string Tag, ClipTagSource Source)> Change,
    IReadOnlyList<string> Delete,
    IReadOnlyList<string> Final)
{
    /// <summary>The tags of the clip changed (sources alone do not count).</summary>
    public bool TagSetChanged => Add.Count > 0 || Delete.Count > 0;
}

/// <summary>
/// The one rule for the tag rows of a clip (plan m6-clips "Tag sources"): every derived tag is <c>Folder</c>, every
/// other kept or requested tag is <c>Manual</c>. Shared by the scan and <c>PUT /clips/{itemId}/tags</c>.
/// </summary>
public static class ClipTagSync
{
    /// <summary>
    /// Final set = <paramref name="derived"/> union the manual tags: the existing ones when
    /// <paramref name="requestedManual"/> is null (scan), otherwise the requested ones (PUT).
    /// </summary>
    public static ClipTagChanges Plan(
        IReadOnlySet<string> derived,
        IReadOnlyCollection<(string Tag, ClipTagSource Source)> existing,
        IReadOnlySet<string>? requestedManual)
    {
        ArgumentNullException.ThrowIfNull(derived);
        ArgumentNullException.ThrowIfNull(existing);
        var final = new SortedDictionary<string, ClipTagSource>(StringComparer.Ordinal);
        foreach (var tag in derived)
            final[tag] = ClipTagSource.Folder;
        var manual = requestedManual ?? existing.Where(e => e.Source == ClipTagSource.Manual).Select(e => e.Tag);
        foreach (var tag in manual)
            final.TryAdd(tag, ClipTagSource.Manual);

        var current = new Dictionary<string, ClipTagSource>(StringComparer.Ordinal);
        foreach (var (tag, source) in existing)
            current[tag] = source;
        var add = new List<(string, ClipTagSource)>();
        var change = new List<(string, ClipTagSource)>();
        foreach (var (tag, source) in final)
        {
            if (!current.TryGetValue(tag, out var was))
                add.Add((tag, source));
            else if (was != source)
                change.Add((tag, source));
        }
        var delete = current.Keys.Where(t => !final.ContainsKey(t)).Order(StringComparer.Ordinal).ToList();
        return new ClipTagChanges(add, change, delete, [.. final.Keys]);
    }
}
