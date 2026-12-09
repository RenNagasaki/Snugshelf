namespace Snugshelf.Core.Entities;

/// <summary>
/// An entry a Sonarr/Radarr instance holds (D148): a movie that is monitored or has a file, a show with at least one held
/// season. Written only by the library sync; the quality is derived on read from the instance's request targets.
/// </summary>
public sealed class ArrLibraryEntry : Entity
{
    /// <summary>Rows not refreshed for this long are ignored on read (an instance that stopped answering).</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    public Guid ArrInstanceId { get; set; }

    /// <summary>Radarr movie id or Sonarr series id.</summary>
    public int EntryId { get; set; }

    public DiscoverKind Kind { get; set; }

    public string? TmdbId { get; set; }

    public string? TvdbId { get; set; }

    public int QualityProfileId { get; set; }

    /// <summary>Shows: the held season numbers (Sonarr numbering), ascending, never empty; <c>null</c> for movies.</summary>
    public List<int>? HeldSeasons { get; set; }

    public DateTimeOffset SyncedAt { get; set; }
}
