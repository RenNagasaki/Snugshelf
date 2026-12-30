namespace Snugshelf.Addons.Arr;

/// <summary>Names the host and stored rows know this addon's parts by; they never change.</summary>
internal static class ArrNames
{
    public const string AddonId = "snugshelf.arr";

    public const string Sonarr = "sonarr";

    public const string Radarr = "radarr";

    /// <summary>The named HTTP client; the host calls it <c>addon:snugshelf.arr:arr</c>.</summary>
    public const string HttpClient = "arr";

    public const string TmdbProviderId = "tmdb";

    public const string TvdbProviderId = "tvdb";
}
