using Snugshelf.Core.Catalogue;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// The *arr side of a title's ids (D166, decision 7): Radarr adds by the TMDB key, Sonarr by the
/// <see cref="TransitionalCatalogue.TvdbProviderId"/> alternate id.
/// </summary>
public static class ArrRequestTitleIds
{
    /// <summary>The TMDB key of a title of the TMDB catalogue, else <c>null</c>.</summary>
    public static string? TmdbKey(CatalogueId id) => TransitionalCatalogue.IsTmdb(id) ? id.Key : null;


    public static string? TvdbOf(IReadOnlyDictionary<string, string>? alternateIds) =>
        alternateIds is not null && alternateIds.TryGetValue(TransitionalCatalogue.TvdbProviderId, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
