namespace Snugshelf.Addons.Tmdb;

/// <summary>Names the host knows the anime parts by. The job and the timer are stored by the host and never change.</summary>
internal static class AnimeNames
{
    /// <summary>The job, which the host stores as <c>snugshelf.tmdb:anime-mapping</c>, and the timer that queues it.</summary>
    public const string Mapping = "anime-mapping";

    /// <summary>The failure code of the job, which the host stores as <c>snugshelf.tmdb.download_failed</c>.</summary>
    public const string DownloadFailed = "download_failed";

    /// <summary>The named HTTP client of AniList.</summary>
    public const string AniListClient = "anilist";

    /// <summary>The named HTTP client of the mapping download.</summary>
    public const string MappingClient = "anime-mapping";
}
