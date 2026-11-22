using Snugshelf.Core.Items;

namespace Snugshelf.Data.Home;

/// <summary>Angaben für alle Hubs eines Aufrufs von <c>GET /home</c>.</summary>
public sealed record HomeContext(DateTimeOffset Now, int Limit);

/// <summary>Ein Hub: Schlüssel (Titel übersetzt der Client über <c>browse.hubs.&lt;key&gt;</c>), optional die Bibliothek, Items in Reihenfolge.</summary>
public sealed record HomeHubResult(string Key, Guid? LibraryId, IReadOnlyList<Guid> ItemIds);

/// <summary>
/// Ein Hub der Startseite (M2 Welle 0b, Review Restplan H-4, Review <c>2026-11-21-m2-plans</c> B-3): je Modul registriert
/// (M2 „Zuletzt hinzugefügt“, M3 „Weiterschauen“/„Nächste Folge“, M4 „Bald gelöscht“). Liefert nur Item-IDs, die Karten
/// baut <c>HomeEndpoints</c> im Host für alle Hubs in einer Abfrage und filtert sie noch einmal über <c>VisibleItemsFor</c>.
/// Ein Hub darf mehrere Ergebnisse liefern (z. B. eines je Bibliothek), leere fallen weg.
/// </summary>
public interface IHomeHub
{
    /// <summary>Reihenfolge auf der Seite, kleinere zuerst (Lücken lassen, 10er).</summary>
    int Order { get; }

    Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken);
}
