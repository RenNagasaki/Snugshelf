using Snugshelf.Core.Requests;

namespace Snugshelf.Metadata.Notifications;

/// <summary>The date window <c>(Start, End]</c> of one air check, both dates in <c>Server:TimeZone</c>.</summary>
public readonly record struct AirWindow(DateOnly Start, DateOnly End)
{
    public bool Contains(DateOnly date) => date > Start && date <= End;
}

/// <summary>The rules of <c>episode-aired</c> (D155 (e)) without I/O.</summary>
public static class EpisodeAirRules
{
    /// <summary>The calendar date of <paramref name="instant"/> in <paramref name="zone"/>.</summary>
    public static DateOnly DateIn(DateTimeOffset instant, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
    }

    /// <summary>
    /// <c>(checkedThrough, today]</c>; <c>null</c> on the first run (nothing checked yet: it only records today) and when
    /// today is already checked.
    /// </summary>
    public static AirWindow? Window(DateOnly? checkedThrough, DateOnly today) =>
        checkedThrough is { } start && start < today ? new AirWindow(start, today) : null;

    /// <summary>
    /// Regular seasons (number above 0) that can hold an episode airing in <paramref name="window"/>: started on or before
    /// its end, and no later season started on or before its start (that season replaced it before the window).
    /// </summary>
    public static IReadOnlyList<int> CandidateSeasons(IReadOnlyList<DiscoverSeason> seasons, AirWindow window)
    {
        ArgumentNullException.ThrowIfNull(seasons);
        var regular = seasons.Where(s => s.Number > 0).OrderBy(s => s.Number).ToList();
        var result = new List<int>();
        for (var i = 0; i < regular.Count; i++)
        {
            if (regular[i].AirDate is not { } started || started > window.End)
                continue;
            var replaced = regular.Skip(i + 1).Any(later => later.AirDate is { } next && next <= window.Start);
            if (!replaced)
                result.Add(regular[i].Number);
        }
        return result;
    }

    /// <summary>An episode notifies a watcher when its air date is not before the date the show went on the watchlist (both in the zone).</summary>
    public static bool Notifies(DateOnly airDate, DateTimeOffset watchlistAddedAt, TimeZoneInfo zone) => airDate >= DateIn(watchlistAddedAt, zone);
}
