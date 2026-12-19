namespace Snugshelf.Core.Events;

/// <summary>
/// Externe IDs eines Items gesetzt oder geändert, auch beim ersten Match eines neuen oder reaktivierten Items
/// (ARCHITECTURE §3, D31, D40, D48). Abonnent ab M3.5: <c>Import</c> (Job <c>import-rematch</c>). Nach dem Commit.
/// </summary>
public sealed record ItemIdentityChanged(Guid LibraryId, IReadOnlyList<Guid> ItemIds) : IDomainEvent;

/// <summary>
/// Ein Scan hat Items als entfernt markiert (<c>RemovedAt</c> gesetzt, nach dem Commit). Abonnent: der
/// Sichtbarkeits-Cache (<c>IItemVisibilityCache.InvalidateItems</c>). Reaktivierte Items meldet <see cref="ItemsScanned"/>.
/// </summary>
public sealed record ItemsRemoved(Guid LibraryId, IReadOnlyList<Guid> ItemIds) : IDomainEvent;

/// <summary>
/// Ein Scan hat Items angelegt, reaktiviert oder ihre Dateien geändert (nach dem Commit). Abonnent: <c>Metadata</c>
/// (Match und Metadaten, ARCHITECTURE §5 Schritt 4), so kennen sich Scanner und Metadaten nicht.
/// </summary>
public sealed record ItemsScanned(Guid LibraryId, IReadOnlyList<Guid> ItemIds) : IDomainEvent;

/// <summary>
/// Eine Session wurde gestartet, ersetzt (Ende <c>Replaced</c> durch eine neue des Devices), hat eine neue Entscheidung
/// (<c>decide</c> mit <c>sessionId</c>) oder endete (D81, H-2). Veröffentlicht vom Session-Register nach dem Commit,
/// abonniert von <c>ITranscodeManager</c> (FFmpeg beenden oder neu starten, <c>/transcode/{sessionId}</c> löschen).
/// </summary>
public sealed record PlaybackSessionChanged(Guid SessionId, Snugshelf.Core.Playback.PlaybackSessionChangeKind Kind, Snugshelf.Core.Entities.SessionEndReason? EndReason = null) : IDomainEvent;

/// <summary>
/// Die Lösch-Regeln haben Dateien selbst gelöscht oder in den Papierkorb verschoben (nach dem Commit, ARCHITECTURE §3,
/// D106 (6)). Den Teil-Scan stellt <c>CleanupScanRequests</c> mit denselben IDs ein, das Event dient Caches und Logs.
/// </summary>
public sealed record FilesDeleted(Guid LibraryId, IReadOnlyList<Guid> MediaFileIds) : IDomainEvent;

/// <summary>
/// Ein Kandidat hat seinen Zustand geändert (nach dem Commit, von <c>ICleanupCandidates</c>). Daraus wird das
/// Client-Event <c>cleanup-candidate</c>; <see cref="DeleteAt"/> nur bei aktiven Kandidaten.
/// </summary>
public sealed record CleanupCandidateChanged(Guid CandidateId, Guid ItemId, Guid LibraryId, Snugshelf.Core.Entities.CleanupCandidateState State,
    DateTimeOffset? DeleteAt) : IDomainEvent;

/// <summary>Ein Lauf hat begonnen, wurde angehalten oder ist beendet (nach dem Commit). Daraus wird <c>cleanup-run</c> (nur Admins).</summary>
public sealed record CleanupRunChanged(Guid RunId, Guid? RuleId, Snugshelf.Core.Entities.CleanupRunState State,
    Snugshelf.Core.Entities.CleanupPausedReason? PausedReason, int Items, long Bytes) : IDomainEvent;

/// <summary>
/// Clip tags of items changed (after the commit). Published by <c>m6-clips</c>, consumed by <c>m6-schedule</c> (rating
/// recompute of channels whose filler presets pick by tag).
/// </summary>
public sealed record ClipTagsChanged(IReadOnlyList<Guid> ItemIds) : IDomainEvent;

/// <summary>
/// A library became invisible or visible again as a whole (after the commit): <c>DELETE /libraries/{id}</c> set
/// <c>DeletingAt</c>, <c>cancel-delete</c> cleared it. Published by <c>LibraryService</c>; subscriber: the candidate cache
/// of the random home carousel (<c>Metadata/Home/FeaturedCandidateCache</c>).
/// </summary>
public sealed record LibraryAvailabilityChanged(Guid LibraryId) : IDomainEvent;

/// <summary>
/// A scan inserted new items in one batch (after its commit, D155). Re-scanned or reactivated items are not part of it.
/// Subscriber: the <c>episode-on-shelf</c> notifications.
/// </summary>
public sealed record ItemsCreated(Guid LibraryId, IReadOnlyList<Guid> ItemIds) : IDomainEvent;

/// <summary>
/// A theme file (<c>theme.mp3|m4a|ogg</c>) appeared, changed or disappeared in the folder of these movies or in their
/// collection folder (D155 (c)). Published by Scanning, Metadata re-applies only the theme of these items.
/// </summary>
public sealed record ThemeFilesChanged(Guid LibraryId, IReadOnlyList<Guid> ItemIds) : IDomainEvent;

/// <summary>A media request turned <c>Available</c> (after the commit, D155). Subscriber: the <c>request-available</c> notification.</summary>
public sealed record RequestBecameAvailable(Guid RequestId, Guid UserId, Snugshelf.Core.Entities.DiscoverKind Kind, Snugshelf.Core.Catalogue.CatalogueId CatalogueId, bool Is4K) : IDomainEvent;

/// <summary>
/// Items were hard deleted (after the commit of their batch): <c>item-purge</c> or one batch of <c>library-delete</c>.
/// Published by <c>ItemPurger</c> once per committed batch with items, never on rollback. Subscribers: addons (ADDONS.md 3).
/// </summary>
public sealed record ItemPurged(IReadOnlyList<Guid> ItemIds, Guid LibraryId) : IDomainEvent;

/// <summary>A library is gone (after the commit of the final <c>library-delete</c> batch). Subscribers: addons (ADDONS.md 3).</summary>
public sealed record LibraryDeleted(Guid LibraryId) : IDomainEvent;

/// <summary>A user was deleted (after the commit of the deletion, ARCHITECTURE section 7). Subscribers: addons (ADDONS.md 3).</summary>
public sealed record UserDeleted(Guid UserId) : IDomainEvent;

/// <summary>
/// Visibility rules of client event types that are not core types (ADDONS.md 3): addon types <c>&lt;addonId&gt;:&lt;name&gt;</c>.
/// <c>EventVisibility</c> asks it for every type it has no own rule for; an unknown type stays invisible. Without addons
/// <see cref="NoClientEventRules"/>.
/// </summary>
public interface IClientEventRuleSource
{
    /// <summary>Whether the subscriber sees the event; <c>false</c> for a type without a registered rule.</summary>
    bool CanSee(Guid userId, bool isAdmin, IClientEvent clientEvent);
}

/// <summary>The rule source of a host without addons: no extra type is visible.</summary>
public sealed class NoClientEventRules : IClientEventRuleSource
{
    public static NoClientEventRules Instance { get; } = new();

    public bool CanSee(Guid userId, bool isAdmin, IClientEvent clientEvent) => false;
}
