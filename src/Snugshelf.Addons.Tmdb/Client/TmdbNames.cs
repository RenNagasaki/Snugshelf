namespace Snugshelf.Addons.Tmdb;

/// <summary>Names the host knows this addon's parts by. <see cref="ProviderId"/> is also the key of stored external ids and never changes.</summary>
internal static class TmdbNames
{
    public const string ProviderId = "tmdb";

    /// <summary>The named HTTP client of the TMDB API.</summary>
    public const string ApiClient = "tmdb";

    /// <summary>The named HTTP client of the image host; the host gives it no automatic redirects.</summary>
    public const string ImagesClient = "images";

    public const string ApiKeySetting = "api-key";

    public const string RetryDelaySetting = "retry-delay";
}
