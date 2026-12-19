using System.Globalization;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Requests;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations.Sync;

/// <summary>A holding with its catalogue id rows (<c>tmdb</c>, <c>tvdb</c>), in provider order.</summary>
public sealed record ArrHoldingRow(ExternalHolding Holding, IReadOnlyList<ExternalHoldingCatalogueId> CatalogueIds)
{
    public string? IdOf(string provider) => CatalogueIds.FirstOrDefault(c => c.Provider == provider)?.Key;
}

/// <summary>
/// The rows of <see cref="ExternalHolding"/> one bulk call gives (D148), by <see cref="ArrHeldRules"/>. Pure. Unheld entries
/// and entries without a TMDB or TVDB id get no row (nothing could match them); a repeated entry id counts once. Rows come
/// in entry id order (numeric).
/// </summary>
public static class ArrLibraryRows
{
    public static IReadOnlyList<ArrHoldingRow> From(Guid instanceId, ArrBulkEntries bulk, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(bulk);
        var rows = new List<ArrHoldingRow>();
        foreach (var movie in bulk.Movies.GroupBy(m => m.Id).Select(g => g.First()).OrderBy(m => m.Id))
        {
            if (!ArrHeldRules.MovieHeld(movie.Monitored, movie.HasFile) || Id(movie.TmdbId) is not { } tmdbId)
                continue;
            rows.Add(Row(instanceId, movie.Id, ExternalContentKinds.Movie, tmdbId, null, movie.QualityProfileId, null, now));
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
            rows.Add(Row(instanceId, series.Id, ExternalContentKinds.Series, tmdbId, tvdbId, series.QualityProfileId, [.. seasons], now));
        }
        return rows;
    }

    /// <summary>Whether a stored holding and its catalogue ids already say what <paramref name="fresh"/> says (everything except id and time).</summary>
    public static bool SameContent(ExternalHolding stored, IReadOnlyCollection<ExternalHoldingCatalogueId> storedIds, ArrHoldingRow fresh)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(storedIds);
        ArgumentNullException.ThrowIfNull(fresh);
        var row = fresh.Holding;
        return stored.ContentKind == row.ContentKind
            && stored.QualityKey == row.QualityKey
            && (stored.HeldSeasons ?? []).SequenceEqual(row.HeldSeasons ?? [])
            && (stored.HeldSeasons is null) == (row.HeldSeasons is null)
            && storedIds.Count == fresh.CatalogueIds.Count
            && fresh.CatalogueIds.All(c => storedIds.Any(s => s.Provider == c.Provider && s.Key == c.Key));
    }

    private static ArrHoldingRow Row(
        Guid instanceId, int entryId, string contentKind, string? tmdbId, string? tvdbId, int profile, List<int>? seasons, DateTimeOffset now)
    {
        var holding = new ExternalHolding
        {
            ServiceId = instanceId,
            ExternalEntryKey = ArrKeys.Format(entryId),
            ContentKind = contentKind,
            QualityKey = ArrKeys.Format(profile),
            HeldSeasons = seasons,
            SyncedAt = now,
        };
        var ids = new List<ExternalHoldingCatalogueId>();
        if (tmdbId is not null)
            ids.Add(new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = TransitionalCatalogue.TmdbProviderId, Key = tmdbId });
        if (tvdbId is not null)
            ids.Add(new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = TransitionalCatalogue.TvdbProviderId, Key = tvdbId });
        return new ArrHoldingRow(holding, ids);
    }

    private static string? Id(int? value) => value > 0 ? value.Value.ToString(CultureInfo.InvariantCulture) : null;
}
