namespace Snugshelf.Core.Entities;

/// <summary>
/// Eine Wiedergabe, die die Gesehen-Schwelle erreicht hat, ein importierter View oder eine manuelle Markierung
/// (DATA_MODEL „Was ein <c>PlayEvent</c> ist“, D22, D28). Historie ist nie <c>PlaybackSession</c>. Ohne Import-Schlüssel
/// bis M3.5 (DATA_MODEL „Migrationsreihenfolge“).
/// </summary>
public sealed class PlayEvent : Entity
{
    public Guid UserId { get; set; }

    /// <summary>FK <c>RESTRICT</c>: Harte Löschung nur über die Teilnehmer, ab M3.5 nullbar für geparkte Import-Events.</summary>
    public Guid ItemId { get; set; }

    public DateTimeOffset PlayedAt { get; set; }

    public long? DurationTicks { get; set; }

    public PlayOrigin Origin { get; set; }

    /// <summary>
    /// Die Session, aus der ein <see cref="PlayOrigin.Session"/>-Event entstand (M3, D28): partieller Unique-Index, höchstens
    /// ein Event je Session. FK <c>SET NULL</c>, das Aufräumen der Sessions löscht nie Historie.
    /// </summary>
    public Guid? PlaybackSessionId { get; set; }
}

/// <summary>Herkunft eines <see cref="PlayEvent"/> (als Text gespeichert).</summary>
public enum PlayOrigin
{
    Session,
    Import,
    Manual,
}

/// <summary>
/// Zustand eines Items für einen User (DATA_MODEL, D28, D31). <see cref="PlayCount"/> und <see cref="LastPlayedAt"/>
/// sind ein Cache, den nur <c>IPlayCountRebuilder</c> schreibt. Schlüssel <c>(UserId, ItemId)</c>.
/// </summary>
public sealed class UserItemState : IVersioned
{
    public Guid UserId { get; set; }

    public Guid ItemId { get; set; }

    public long PositionTicks { get; set; }

    public int PlayCount { get; set; }

    /// <summary>Maximum aus dem letzten <see cref="PlayEvent"/> und <see cref="LastResumedAt"/> (D28).</summary>
    public DateTimeOffset? LastPlayedAt { get; set; }

    /// <summary>Letztes Anspielen ab <c>Playback:ResumeMinSeconds</c> ohne Event (schreibt M3).</summary>
    public DateTimeOffset? LastResumedAt { get; set; }

    public bool Watched { get; set; }

    public DateTimeOffset? WatchedChangedAt { get; set; }

    /// <summary>Eigene Bewertung, 0 bis 100 (DATA_MODEL „Bewertungen“).</summary>
    public int? Rating { get; set; }

    public bool Favorite { get; set; }

    public long Version { get; set; }
}
