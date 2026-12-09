namespace Snugshelf.Core.Requests;

/// <summary>A Sonarr season as the held rule sees it.</summary>
public sealed record ArrSeasonState(int Number, bool Monitored, int EpisodeFileCount, int TotalEpisodeCount);

/// <summary>A request target of an instance as the quality rule sees it.</summary>
public sealed record ArrTargetProfile(bool Is4K, int QualityProfileId, int? AnimeQualityProfileId);

/// <summary>A held title in one quality (D148), next to open requests in <see cref="RequestAvailability.Of"/>.</summary>
public sealed record HeldTitle(bool Is4K, Guid InstanceId, int EntryId, IReadOnlyList<int>? Seasons);

/// <summary>Which *arr entries are held and in which quality (D148). Pure.</summary>
public static class ArrHeldRules
{
    public static bool MovieHeld(bool monitored, bool hasFile) => monitored || hasFile;

    /// <summary>
    /// A season is held when series and season are monitored, or when it is complete. <c>episodeCount</c> of Sonarr is not
    /// used: for an unmonitored season it counts only episodes with a file.
    /// </summary>
    public static bool SeasonHeld(bool seriesMonitored, ArrSeasonState season)
    {
        ArgumentNullException.ThrowIfNull(season);
        return (seriesMonitored && season.Monitored)
            || (season.TotalEpisodeCount > 0 && season.EpisodeFileCount >= season.TotalEpisodeCount);
    }

    /// <summary>The held season numbers, ascending; empty when the show is not held.</summary>
    public static IReadOnlyList<int> HeldSeasons(bool seriesMonitored, IEnumerable<ArrSeasonState> seasons)
    {
        ArgumentNullException.ThrowIfNull(seasons);
        return [.. seasons.Where(s => SeasonHeld(seriesMonitored, s)).Select(s => s.Number).Distinct().Order()];
    }
}

/// <summary>The quality of a held entry, from the request targets of its instance (D148). Pure.</summary>
public static class ArrLibraryQuality
{
    /// <summary>
    /// <c>null</c> when the instance has no request target. One quality on the instance gives that quality. On a shared
    /// instance the entry is 4K when its profile is the (anime) profile of a 4K target or the profile of a sent or
    /// available 4K request there; a profile used by both qualities counts as 4K.
    /// </summary>
    public static bool? Of(IReadOnlyCollection<ArrTargetProfile> targets, IReadOnlyCollection<int> requested4KProfiles, int qualityProfileId)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(requested4KProfiles);
        if (targets.Count == 0)
            return null;
        var any4K = targets.Any(t => t.Is4K);
        var anyStandard = targets.Any(t => !t.Is4K);
        if (!anyStandard)
            return true;
        if (!any4K)
            return false;
        return targets.Any(t => t.Is4K && (t.QualityProfileId == qualityProfileId || t.AnimeQualityProfileId == qualityProfileId))
            || requested4KProfiles.Contains(qualityProfileId);
    }
}
