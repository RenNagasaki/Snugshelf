using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;

namespace Snugshelf.Integrations.Requests;

/// <summary>
/// The *arr side of a request's title ids (D166): Radarr adds by the TMDB key, Sonarr by the <c>tvdb</c> alternate id.
/// <c>ArrLibraryEntry</c> and the lock <c>arr-request:</c> keep the TMDB key until the plan "Neutral core tables".
/// </summary>
public static class RequestTitleIds
{
    /// <summary>Alternate id of a show Sonarr adds by.</summary>
    public const string Tvdb = "tvdb";

    public static CatalogueId Of(MediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CatalogueId.FromStored(request.CatalogueProvider, request.CatalogueKey);
    }

    /// <summary>The TMDB key of a title of the TMDB catalogue, else <c>null</c>.</summary>
    public static string? TmdbKey(CatalogueId id) => TransitionalCatalogue.IsTmdb(id) ? id.Key : null;

    public static string? TvdbOf(IReadOnlyDictionary<string, string>? alternateIds) =>
        alternateIds is not null && alternateIds.TryGetValue(Tvdb, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>The title lock: today's key <c>arr-request:{kind}:{tmdbId}</c> for TMDB titles, the full id otherwise.</summary>
    public static string LockKey(DiscoverKind kind, CatalogueId id) => JobLockKeys.ArrRequest(kind, TmdbKey(id) ?? id.ToString());
}
