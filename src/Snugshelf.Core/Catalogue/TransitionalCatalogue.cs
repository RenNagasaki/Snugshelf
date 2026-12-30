namespace Snugshelf.Core.Catalogue;

// Transitional: the provider ids the *arr code matches titles by, used by that code only. It goes when the *arr code
// becomes an addon; the core knows TMDB only as a reserved provider (ReservedProviders).
public static class TransitionalCatalogue
{
    public const string TmdbProviderId = "tmdb";

    /// <summary>The TVDB provider id of alternate show ids (Sonarr adds and matches by it); no catalogue serves it.</summary>
    public const string TvdbProviderId = "tvdb";

    public static CatalogueId Tmdb(string key) => CatalogueId.Create(TmdbProviderId, key);

    public static bool IsTmdb(CatalogueId id) => id.Provider == TmdbProviderId;
}
