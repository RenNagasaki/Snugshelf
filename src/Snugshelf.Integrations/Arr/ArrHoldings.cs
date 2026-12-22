using System.Globalization;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Requests;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// The holdings one bulk call gives (D148 (2), decision 7), by <see cref="ArrHeldRules"/>. Pure. Unheld entries and entries
/// without a TMDB or TVDB id give no holding (nothing could match them); a repeated entry id counts once. Holdings come in
/// entry id order (numeric), catalogue ids in the order <c>tmdb</c>, <c>tvdb</c>; the quality key is the quality profile id.
/// </summary>
public static class ArrHoldings
{
    public static IReadOnlyList<RequestHolding> From(ArrBulkEntries bulk)
    {
        ArgumentNullException.ThrowIfNull(bulk);
        var holdings = new List<RequestHolding>();
        foreach (var movie in bulk.Movies.GroupBy(m => m.Id).Select(g => g.First()).OrderBy(m => m.Id))
        {
            if (!ArrHeldRules.MovieHeld(movie.Monitored, movie.HasFile) || Id(movie.TmdbId) is not { } tmdbId)
                continue;
            holdings.Add(Holding(movie.Id, ServiceRules.Movie, tmdbId, null, movie.QualityProfileId, null));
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
            holdings.Add(Holding(series.Id, ServiceRules.Series, tmdbId, tvdbId, series.QualityProfileId, seasons));
        }
        return holdings;
    }

    private static RequestHolding Holding(int entryId, string contentKind, string? tmdbId, string? tvdbId, int profile, IReadOnlyList<int>? seasons)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        if (tmdbId is not null)
            ids[TransitionalCatalogue.TmdbProviderId] = tmdbId;
        if (tvdbId is not null)
            ids[TransitionalCatalogue.TvdbProviderId] = tvdbId;
        return new RequestHolding(ArrKeys.Format(entryId), contentKind, ids, ArrKeys.Format(profile), seasons);
    }

    private static string? Id(int? value) => value > 0 ? value.Value.ToString(CultureInfo.InvariantCulture) : null;
}
