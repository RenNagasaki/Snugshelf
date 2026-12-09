namespace Snugshelf.Core.Entities;

/// <summary>
/// What a request sends to an *arr instance (D145): quality profile, root folder and tags, standard or 4K. An instance may
/// carry targets of both qualities; per (<see cref="Kind"/>, <see cref="Is4K"/>) at most one target is the default.
/// <see cref="Kind"/> is a copy of the instance kind so the default index needs no join.
/// </summary>
public sealed class ArrRequestTarget : Entity, IVersioned
{
    public const int MaxNameLength = 200;

    public const int MaxRootFolderLength = 2048;

    public Guid ArrInstanceId { get; set; }

    public ArrKind Kind { get; set; }

    public required string Name { get; set; }

    public bool Is4K { get; set; }

    public bool IsDefault { get; set; }

    public int QualityProfileId { get; set; }

    public required string RootFolderPath { get; set; }

    public List<int> Tags { get; set; } = [];

    /// <summary>Radarr only, <c>null</c> for Sonarr.</summary>
    public ArrMinimumAvailability? MinimumAvailability { get; set; }

    /// <summary>Sonarr only, <c>null</c> for Radarr.</summary>
    public ArrSeriesType? SeriesType { get; set; }

    /// <summary>Sonarr only, <c>null</c> for Radarr.</summary>
    public bool? SeasonFolders { get; set; }

    /// <summary>Sonarr only: profile for anime series, <c>null</c> = <see cref="QualityProfileId"/>.</summary>
    public int? AnimeQualityProfileId { get; set; }

    /// <summary>Sonarr only: root folder for anime series, <c>null</c> = <see cref="RootFolderPath"/>.</summary>
    public string? AnimeRootFolderPath { get; set; }

    /// <summary>Sonarr only: tags for anime series.</summary>
    public List<int> AnimeTags { get; set; } = [];

    public bool SearchOnAdd { get; set; } = true;

    /// <summary>Adds the requesting user's tag to the *arr entry (D146, <c>RequestTagLabel</c>).</summary>
    public bool TagRequestsWithUser { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>Radarr <c>minimumAvailability</c> values a target may send.</summary>
public enum ArrMinimumAvailability
{
    Announced,
    InCinemas,
    Released,
}

/// <summary>Sonarr <c>seriesType</c> values.</summary>
public enum ArrSeriesType
{
    Standard,
    Daily,
    Anime,
}
