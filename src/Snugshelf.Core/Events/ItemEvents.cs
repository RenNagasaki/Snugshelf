namespace Snugshelf.Core.Events;

/// <summary>
/// Metadaten oder Titel von Items geändert, ohne neue Identität (Refresh, ab <c>m2-metadata-editor</c> der Editor). Nach dem
/// Commit. Abonnent: der Host, der daraus Client-Events <c>item</c> macht (M2 Welle 0b).
/// </summary>
public sealed record ItemsChanged(Guid LibraryId, IReadOnlyList<Guid> ItemIds) : IDomainEvent;

/// <summary>Ein Paar zusammengeführter Items (D67 Punkt 7): <see cref="FromItemId"/> gibt es danach nicht mehr.</summary>
public sealed record MergedItem(Guid FromItemId, Guid IntoItemId);

/// <summary>Items zusammengeführt (D67, ab <c>m2-versions</c> auch Versionen), nach dem Commit. Daraus wird <c>item-merged</c>.</summary>
public sealed record ItemsMerged(Guid LibraryId, IReadOnlyList<MergedItem> Items) : IDomainEvent;

/// <summary>Client-Event <c>item</c>: Item hinzugefügt oder geändert, der Client lädt es neu. Sichtbar wie das Item.</summary>
public sealed record ItemChangedEvent(Guid LibraryId, Guid ItemId, int? EffectiveAgeRating) : IItemClientEvent
{
    public string EventType => ClientEventTypes.Item;

    public object Data => new { itemId = ItemId, libraryId = LibraryId };
}

/// <summary>
/// Client-Event <c>item-merged</c>: <see cref="FromItemId"/> ist jetzt <see cref="ItemId"/> (D67 Punkt 7), offene Seiten
/// leiten um. Sichtbar wie das Ziel.
/// </summary>
public sealed record ItemMergedEvent(Guid LibraryId, Guid FromItemId, Guid ItemId, int? EffectiveAgeRating) : IItemClientEvent
{
    public string EventType => ClientEventTypes.ItemMerged;

    public object Data => new { fromItemId = FromItemId, itemId = ItemId, libraryId = LibraryId };
}

/// <summary>
/// Client-Event <c>library-changed</c>: zu viele Änderungen für einzelne Events (Drossel, Review <c>2026-11-21-m2-plans</c>
/// H-3), der Client verwirft die Listen der Bibliothek. Ohne Item-Daten, sichtbar mit Zugriff auf die Bibliothek.
/// With <paramref name="UserId"/> the change concerns only that user's view of the library (YouTube per user, D164):
/// then only that user sees it, admins included.
/// </summary>
public sealed record LibraryChangedEvent(Guid LibraryId, Guid? UserId = null) : IClientEvent
{
    public string EventType => ClientEventTypes.LibraryChanged;

    public object Data => new { libraryId = LibraryId };
}

/// <summary>Client-Event <c>item-state</c>: Benutzerstatus geändert (anderer Tab, anderes Gerät). Nur der eigene User.</summary>
public sealed record ItemStateChangedEvent(Guid UserId, IReadOnlyList<Guid> ItemIds) : IClientEvent
{
    public string EventType => ClientEventTypes.ItemState;

    public object Data => new { itemIds = ItemIds };
}
