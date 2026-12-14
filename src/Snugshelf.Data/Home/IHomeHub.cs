using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Data.Home;

/// <summary>
/// Angaben für alle Hubs eines Aufrufs von <c>GET /home</c>. <see cref="Seed"/> drives seeded random hubs (D152): the
/// same seed gives the same selection as long as the candidates do not change. <see cref="LibraryId"/> (library Start tab,
/// D155) limits every hub that honours it to items of that library. <see cref="Language"/> is the request language
/// (<c>en</c> or <c>de</c>) for hubs that carry their own title (addon hubs).
/// </summary>
public sealed record HomeContext(DateTimeOffset Now, int Limit, int Seed = 0, Guid? LibraryId = null, string Language = "en")
{
    /// <summary><paramref name="items"/> limited to <see cref="LibraryId"/> when it is set.</summary>
    public IQueryable<Item> InLibrary(IQueryable<Item> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (LibraryId is not { } libraryId)
            return items;
        return items.Where(i => i.LibraryId == libraryId);
    }
}

/// <summary>Ein Hub: Schlüssel (Titel übersetzt der Client über <c>browse.hubs.&lt;key&gt;</c>), optional die Bibliothek, Items in Reihenfolge.</summary>
/// <remarks>
/// <see cref="Mode"/> only for the carousel hub <c>featured</c> (<c>newest</c> or <c>random</c>, D152), so every client labels it from the same response.
/// <see cref="Title"/> only for addon hubs (key <c>&lt;addonId&gt;:&lt;name&gt;</c>): the addon's title in the request language, English as fallback.
/// </remarks>
public sealed record HomeHubResult(string Key, Guid? LibraryId, IReadOnlyList<Guid> ItemIds, string? Mode = null, string? Title = null);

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
