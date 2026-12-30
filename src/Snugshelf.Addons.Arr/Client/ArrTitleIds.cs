namespace Snugshelf.Addons.Arr;

/// <summary>The *arr side of a title's ids (D166): Radarr adds by the TMDB key, Sonarr by the alternate TVDB id.</summary>
internal static class ArrTitleIds
{
    /// <summary>The key of a title of the TMDB catalogue, else <c>null</c>.</summary>
    public static string? TmdbKey(string catalogueProviderId, string catalogueKey) =>
        catalogueProviderId == ArrNames.TmdbProviderId ? catalogueKey : null;

    public static string? TvdbOf(IReadOnlyDictionary<string, string>? alternateIds) =>
        alternateIds is not null && alternateIds.TryGetValue(ArrNames.TvdbProviderId, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
