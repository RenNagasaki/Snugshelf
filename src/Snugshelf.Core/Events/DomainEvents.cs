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
