namespace Snugshelf.Addons.Arr;

internal sealed record ArrSystemStatus(string? AppName, string? InstanceName, string? Version);

internal sealed record ArrRootFolder(int Id, string? Path, bool Accessible);

internal sealed record ArrQualityProfile(int Id, string? Name);

internal sealed record ArrTag(int Id, string? Label);

internal sealed record ArrSeries(int Id, string? Title, string? Path, ArrSeriesStatistics? Statistics)
{
    public int? TvdbId { get; init; }

    public int? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    public bool Monitored { get; init; }

    public List<ArrSeason>? Seasons { get; init; }

    public int QualityProfileId { get; init; }
}

/// <summary><c>SeasonResource</c> (Sonarr).</summary>
internal sealed record ArrSeason(int SeasonNumber, bool Monitored)
{
    public ArrSeasonStatistics? Statistics { get; init; }
}

/// <summary>
/// <c>SeasonStatisticsResource</c> (Sonarr): <c>episodeCount</c> counts episodes that are monitored and aired, or have a
/// file; <c>episodeFileCount</c> those with a file; <c>totalEpisodeCount</c> every episode of the season
/// (<c>SeriesStatisticsRepository</c>, develop 5c6c271fda).
/// </summary>
internal sealed record ArrSeasonStatistics(int EpisodeCount, int EpisodeFileCount)
{
    public int TotalEpisodeCount { get; init; }
}

/// <summary><c>QueueResourcePagingResource</c>.</summary>
internal sealed record ArrQueuePage(int Page, int PageSize, int TotalRecords, List<ArrQueueRecord>? Records);

/// <summary>
/// <c>QueueResource</c>, only the read fields: Radarr <c>movieId</c>, Sonarr <c>seriesId</c>/<c>seasonNumber</c>, <c>size</c>
/// and <c>sizeleft</c> in bytes, <c>estimatedCompletionTime</c>.
/// </summary>
internal sealed record ArrQueueRecord(double Size, double Sizeleft, DateTimeOffset? EstimatedCompletionTime)
{
    public int? MovieId { get; init; }

    public int? SeriesId { get; init; }

    public int? SeasonNumber { get; init; }
}

/// <summary><c>EpisodeResource</c> (Sonarr), only the read fields.</summary>
internal sealed record ArrEpisode(int Id, int SeriesId, int SeasonNumber, int EpisodeNumber, bool Monitored, int EpisodeFileId);

internal sealed record ArrSeriesStatistics(int EpisodeFileCount);

/// <summary><c>EpisodeFileResource</c> (Sonarr) and <c>MovieFileResource</c> (Radarr), only the read fields.</summary>
internal sealed record ArrMediaFile(int Id, string? Path, long Size, DateTimeOffset? DateAdded)
{
    /// <summary>Radarr only.</summary>
    public int? MovieId { get; init; }

    /// <summary>Sonarr only.</summary>
    public int? SeriesId { get; init; }

    /// <summary>Sonarr only.</summary>
    public int? SeasonNumber { get; init; }
}

internal sealed record ArrMovie(int Id, string? Title, string? Path, bool HasFile, ArrMediaFile? MovieFile)
{
    public int? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    public bool Monitored { get; init; }

    public int QualityProfileId { get; init; }
}
