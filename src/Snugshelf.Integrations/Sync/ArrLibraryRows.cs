using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Sync;

/// <summary>
/// The rows of <see cref="ArrLibraryEntry"/> one bulk call gives (D148), by <see cref="ArrHeldRules"/>. Pure. Unheld entries
/// and entries without a TMDB or TVDB id get no row (nothing could match them); a repeated entry id counts once.
/// </summary>
public static class ArrLibraryRows
{
    public static IReadOnlyList<ArrLibraryEntry> From(Guid instanceId, ArrBulkEntries bulk, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(bulk);
        var rows = new List<ArrLibraryEntry>();
        foreach (var movie in bulk.Movies.GroupBy(m => m.Id).Select(g => g.First()).OrderBy(m => m.Id))
        {
            if (!ArrHeldRules.MovieHeld(movie.Monitored, movie.HasFile) || Id(movie.TmdbId) is not { } tmdbId)
                continue;
            rows.Add(Row(instanceId, movie.Id, DiscoverKind.Movie, tmdbId, null, movie.QualityProfileId, null, now));
        }
        foreach (var series in bulk.Series.GroupBy(s => s.Id).Select(g => g.First()).OrderBy(s => s.Id))
        {
            var (tmdbId, tvdbId) = (Id(series.TmdbId), Id(series.TvdbId));
            if (tmdbId is null && tvdbId is null)
                continue;
            var seasons = ArrHeldRules.HeldSeasons(series.Monitored, (series.Seasons ?? []).Select(s => new ArrSeasonState(
                s.SeasonNumber, s.Monitored, s.Statistics?.EpisodeFileCount ?? 0, s.Statistics?.TotalEpisodeCount ?? 0)));
            if (seasons.Count == 0)
                continue;
            rows.Add(Row(instanceId, series.Id, DiscoverKind.Show, tmdbId, tvdbId, series.QualityProfileId, [.. seasons], now));
        }
        return rows;
    }

    /// <summary>Whether a stored row already says what <paramref name="fresh"/> says (everything except id and time).</summary>
    public static bool SameContent(ArrLibraryEntry stored, ArrLibraryEntry fresh)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(fresh);
        return stored.Kind == fresh.Kind
            && stored.TmdbId == fresh.TmdbId
            && stored.TvdbId == fresh.TvdbId
            && stored.QualityProfileId == fresh.QualityProfileId
            && (stored.HeldSeasons ?? []).SequenceEqual(fresh.HeldSeasons ?? [])
            && (stored.HeldSeasons is null) == (fresh.HeldSeasons is null);
    }

    private static ArrLibraryEntry Row(
        Guid instanceId, int entryId, DiscoverKind kind, string? tmdbId, string? tvdbId, int profile, List<int>? seasons, DateTimeOffset now) => new()
        {
            ArrInstanceId = instanceId,
            EntryId = entryId,
            Kind = kind,
            TmdbId = tmdbId,
            TvdbId = tvdbId,
            QualityProfileId = profile,
            HeldSeasons = seasons,
            SyncedAt = now,
        };

    private static string? Id(int? value) => value > 0 ? value.Value.ToString(CultureInfo.InvariantCulture) : null;
}
