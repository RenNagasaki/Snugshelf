namespace Snugshelf.Core.Catalogue;

// Transitional: the only catalogue provider until the tmdb addon plan moves TMDB into snugshelf.tmdb and removes
// this class; Core and Data spell the provider id nowhere else.
public static class TransitionalCatalogue
{
    public const string TmdbProviderId = "tmdb";

    /// <summary>The TVDB provider id of alternate show ids (Sonarr adds and matches by it); no catalogue serves it.</summary>
    public const string TvdbProviderId = "tvdb";

    public static CatalogueId Tmdb(string key) => CatalogueId.Create(TmdbProviderId, key);

    public static bool IsTmdb(CatalogueId id) => id.Provider == TmdbProviderId;
}
