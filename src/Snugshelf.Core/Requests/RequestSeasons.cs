namespace Snugshelf.Core.Requests;

/// <summary>Result of fitting the asked seasons to what is present and already requested.</summary>
public sealed record SeasonSelection(IReadOnlyList<int> Requested, IReadOnlyList<int> DroppedAsPresent, IReadOnlyList<int> DroppedAsOpen)
{
    /// <summary>The code when nothing is left, otherwise <c>null</c>: an open request wins over presence.</summary>
    public string? RefusalCode => Requested.Count > 0 ? null
        : DroppedAsOpen.Count > 0 ? RequestErrors.Duplicate : RequestErrors.AlreadyAvailable;
}

/// <summary>Season rules of a show request (D146, REQUESTS "Request flow" steps 3 and 5). Pure.</summary>
public static class RequestSeasons
{
    /// <summary>
    /// Sorted, distinct seasons when every one exists at TMDB; <c>null</c> when the list is empty or names an unknown
    /// season. Season 0 (specials) counts only when listed.
    /// </summary>
    public static IReadOnlyList<int>? Normalize(IReadOnlyCollection<int>? asked, IReadOnlyCollection<int> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        if (asked is null || asked.Count == 0)
            return null;
        var result = asked.Distinct().Order().ToList();
        return result.All(known.Contains) ? result : null;
    }

    /// <summary>Every TMDB season but specials: what "all" means in the dialog at request time.</summary>
    public static IReadOnlyList<int> All(IEnumerable<int> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        return known.Where(s => s > 0).Distinct().Order().ToList();
    }

    /// <summary>Drops seasons present in the quality and seasons of open requests in the quality.</summary>
    public static SeasonSelection Select(IReadOnlyList<int> asked, IReadOnlySet<int> present, IReadOnlySet<int> open)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ArgumentNullException.ThrowIfNull(present);
        ArgumentNullException.ThrowIfNull(open);
        var droppedPresent = asked.Where(present.Contains).ToList();
        var droppedOpen = asked.Where(s => !present.Contains(s) && open.Contains(s)).ToList();
        var requested = asked.Where(s => !present.Contains(s) && !open.Contains(s)).ToList();
        return new SeasonSelection(requested, droppedPresent, droppedOpen);
    }
}
