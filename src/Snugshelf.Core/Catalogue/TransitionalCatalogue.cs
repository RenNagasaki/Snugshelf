namespace Snugshelf.Core.Catalogue;

/// <summary>How a catalogue title id from a client is answered (D166).</summary>
public enum CatalogueTitleCheck
{
    /// <summary>A title id of a catalogue this server serves.</summary>
    Served,

    /// <summary>Malformed, or a key the provider can never have: 400 <c>discover.id_invalid</c>.</summary>
    Invalid,

    /// <summary>Well-formed, but no catalogue serves the provider: answered like an unknown title.</summary>
    NotServed,
}

// Transitional: the only catalogue provider until the tmdb addon plan moves TMDB into snugshelf.tmdb and removes
// this class; Core and Data spell the provider id nowhere else.
public static class TransitionalCatalogue
{
    public const string TmdbProviderId = "tmdb";

    /// <summary>The TVDB provider id of alternate show ids (Sonarr adds and matches by it); no catalogue serves it.</summary>
    public const string TvdbProviderId = "tvdb";

    public static CatalogueId Tmdb(string key) => CatalogueId.Create(TmdbProviderId, key);

    public static bool IsTmdb(CatalogueId id) => id.Provider == TmdbProviderId;

    /// <summary>A TMDB id: a positive decimal number of at most 12 digits without a leading zero.</summary>
    public static bool IsTmdbKey(string? key) =>
        key is { Length: > 0 and <= 12 } && key[0] != '0' && key.All(char.IsAsciiDigit);

    public static CatalogueTitleCheck CheckTitle(CatalogueId id) =>
        id.Provider is null ? CatalogueTitleCheck.Invalid
        : !IsTmdb(id) ? CatalogueTitleCheck.NotServed
        : IsTmdbKey(id.Key) ? CatalogueTitleCheck.Served
        : CatalogueTitleCheck.Invalid;

    public static CatalogueTitleCheck CheckTitle(string? value, out CatalogueId id)
    {
        if (!CatalogueId.TryParse(value, out id))
            return CatalogueTitleCheck.Invalid;
        return CheckTitle(id);
    }
}
