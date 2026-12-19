namespace Snugshelf.Core.Entities;

/// <summary>
/// An entry a service holds (D148, ADDONS.md 6.3): for *arr a movie that is monitored or has a file, a show with at least
/// one held season. Written only by the library sync; its catalogue ids are <see cref="ExternalHoldingCatalogueId"/>
/// rows. For *arr the quality is derived on read from the service's request targets.
/// </summary>
public sealed class ExternalHolding : Entity
{
    public const int MaxEntryKeyLength = 200;

    public const int MaxQualityKeyLength = 200;

    /// <summary>Rows not refreshed for this long are ignored on read (a service that stopped answering).</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    public Guid ServiceId { get; set; }

    /// <summary>The service's id of the entry (*arr: Radarr movie id or Sonarr series id as decimal text).</summary>
    public required string ExternalEntryKey { get; set; }

    /// <summary>One of <see cref="ExternalContentKinds"/>.</summary>
    public required string ContentKind { get; set; }

    /// <summary>The service's quality key (*arr: quality profile id as decimal text).</summary>
    public required string QualityKey { get; set; }

    /// <summary>Shows: the held season numbers (service numbering), ascending, never empty; <c>null</c> for movies.</summary>
    public List<int>? HeldSeasons { get; set; }

    public DateTimeOffset SyncedAt { get; set; }
}

/// <summary>
/// One catalogue id of an <see cref="ExternalHolding"/>, one row per provider, looked up by (provider, key) so a show is
/// found by its tvdb id even without a tmdb id.
/// </summary>
public sealed class ExternalHoldingCatalogueId
{
    public Guid HoldingId { get; set; }

    public required string Provider { get; set; }

    public required string Key { get; set; }
}
