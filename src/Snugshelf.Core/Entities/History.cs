namespace Snugshelf.Core.Entities;

/// <summary>
/// Eine Wiedergabe, die die Gesehen-Schwelle erreicht hat, ein importierter View oder eine manuelle Markierung
/// (DATA_MODEL „Was ein <c>PlayEvent</c> ist“, D22, D28). Historie ist nie <c>PlaybackSession</c>. Import-Events tragen
/// <see cref="ImportSourceId"/>, <see cref="SourceKey"/> und <see cref="SourceItemKey"/> (M3.5, D28, D90, D91).
/// </summary>
public sealed class PlayEvent : Entity
{
    public Guid UserId { get; set; }

    /// <summary>
    /// FK <c>RESTRICT</c>: Harte Löschung nur über die Teilnehmer. <c>null</c> nur bei <see cref="PlayOrigin.Import"/>
    /// (geparkt: Quell-Item ohne Treffer, zählt nirgends, D31, D47), als CHECK in beiden Providern.
    /// </summary>
    public Guid? ItemId { get; set; }

    public DateTimeOffset PlayedAt { get; set; }

    public long? DurationTicks { get; set; }

    public PlayOrigin Origin { get; set; }

    /// <summary>
    /// Die Session, aus der ein <see cref="PlayOrigin.Session"/>-Event entstand (M3, D28): partieller Unique-Index, höchstens
    /// ein Event je Session. FK <c>SET NULL</c>, das Aufräumen der Sessions löscht nie Historie.
    /// </summary>
    public Guid? PlaybackSessionId { get; set; }

    /// <summary>Quelle eines Import-Events, FK <c>RESTRICT</c> (Quellen werden nur archiviert, D44).</summary>
    public Guid? ImportSourceId { get; set; }

    /// <summary>Eintrag der Quelle samt Zeitpunkt (Plex <c>&lt;historyKey&gt;:&lt;viewedAt&gt;</c>, D90). Unique mit Quelle und User.</summary>
    public string? SourceKey { get; set; }

    /// <summary>Quell-Item, dem der Offset zugeordnet wird (D31, D91). Kein FK, gematchte Events überleben ein <c>purge</c> (D44).</summary>
    public string? SourceItemKey { get; set; }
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

    /// <summary>Auf der Merkliste seit (D122), <c>null</c> = nicht auf der Merkliste.</summary>
    public DateTimeOffset? WatchlistAddedAt { get; set; }

    /// <summary>
    /// Last save of the row (any column), stamped by the context from its clock at <c>SaveChanges</c> (D157 (1));
    /// <c>updatedSince</c> of <c>GET /items</c> filters on it per caller.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }

    public long Version { get; set; }
}
