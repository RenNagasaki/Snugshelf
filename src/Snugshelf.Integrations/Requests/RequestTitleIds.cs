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

    /// <summary>The ids an *arr holding of the title can carry: its catalogue id and its alternate ids.</summary>
    public static IReadOnlyCollection<CatalogueId> HoldingIdsOf(CatalogueId id, IReadOnlyDictionary<string, string>? alternateIds)
    {
        var ids = new List<CatalogueId> { id };
        foreach (var (provider, value) in alternateIds ?? new Dictionary<string, string>())
        {
            if (!string.IsNullOrWhiteSpace(value) && CatalogueId.TryCreate(provider, value.Trim(), out var alternate))
                ids.Add(alternate);
        }
        return ids;
    }

    public static string? TvdbOf(IReadOnlyDictionary<string, string>? alternateIds) =>
        alternateIds is not null && alternateIds.TryGetValue(TransitionalCatalogue.TvdbProviderId, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
