namespace Snugshelf.Addons.Video;

internal static class VideoMetadataProviders
{
    /// <summary>Local NFO files first, then TMDB (D169 (4)).</summary>
    public static IReadOnlyList<string> Default { get; } = ["nfo", "tmdb"];
}
