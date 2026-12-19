using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Integrations.Requests;

/// <summary>
/// The *arr side of a request's title ids (D166): Radarr adds by the TMDB key, Sonarr by the
/// <see cref="TransitionalCatalogue.TvdbProviderId"/> alternate id.
/// </summary>
public static class RequestTitleIds
{
    public static CatalogueId Of(MediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CatalogueId.FromStored(request.CatalogueProvider, request.CatalogueKey);
    }

    /// <summary>The TMDB key of a title of the TMDB catalogue, else <c>null</c>.</summary>
    public static string? TmdbKey(CatalogueId id) => TransitionalCatalogue.IsTmdb(id) ? id.Key : null;

    public static string? TvdbOf(IReadOnlyDictionary<string, string>? alternateIds) =>
        alternateIds is not null && alternateIds.TryGetValue(TransitionalCatalogue.TvdbProviderId, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
