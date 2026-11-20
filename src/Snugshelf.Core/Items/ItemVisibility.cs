using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Items;

/// <summary>
/// Wer Items sieht (ARCHITECTURE §7, §11, DATA_MODEL „Altersfreigabe“): Grundlage von <c>VisibleItemsFor</c>
/// (<c>Data/Items</c>) und von <see cref="IItemVisibilityCache"/>. Admins sehen alle Bibliotheken, die Altersfreigabe gilt
/// für sie nicht. <see cref="LibraryIds"/> ist der Bibliothekszugriff des Users (<c>UserLibraryAccess</c>).
/// </summary>
public sealed record ItemViewer(Guid UserId, bool IsAdmin, IReadOnlySet<Guid> LibraryIds, int? MaxAge, UnratedPolicy UnratedPolicy)
{
    /// <summary>Sicht eines Admins, ohne Bibliotheks- und Altersgrenze.</summary>
    public static ItemViewer Admin(Guid userId) => new(userId, true, new HashSet<Guid>(), null, UnratedPolicy.Show);

    /// <summary>
    /// Dieselbe Regel wie <c>VisibleItemsFor</c> für ein einzelnes Item, im Speicher (Events, Cache). Bis Plan
    /// <c>m1-age</c> nur der Bibliothekszugriff, <paramref name="effectiveAgeRating"/> wirkt danach mit
    /// <see cref="MaxAge"/> und <see cref="UnratedPolicy"/>.
    /// </summary>
    public bool CanSee(Guid libraryId, int? effectiveAgeRating) => IsAdmin || LibraryIds.Contains(libraryId);
}

/// <summary>
/// Sichtbarkeit im Speicher (ARCHITECTURE §7: Cache je User für <c>/images</c>, SSE und später <c>Cleanup</c>).
/// Umsetzung in <c>Data/Items/ItemVisibilityCache</c>. Verworfen wird nur nach dem Commit, nie davor: Bibliothekszugriff,
/// Rolle, Sperren, Löschen, <c>MaxAge</c> oder <c>UnratedPolicy</c> eines Users → <see cref="InvalidateUser"/>,
/// <c>EffectiveAgeRating</c> oder <c>RemovedAt</c> eines Items → <see cref="InvalidateItems"/>, Massen-Änderungen →
/// <see cref="InvalidateAll"/>.
/// </summary>
public interface IItemVisibilityCache
{
    /// <summary>Sicht des Users, bei Fehltreffer aus der DB. <c>null</c> = kein (oder ein System-)User.</summary>
    ValueTask<ItemViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Wie <see cref="GetViewerAsync"/>, synchron für Aufrufer ohne <c>await</c> (Sichtbarkeit von Events). Ein
    /// Fehltreffer liest einmal synchron aus der DB, <c>GET /events</c> füllt den Eintrag beim Verbinden vor.
    /// </summary>
    ItemViewer? GetViewer(Guid userId);

    /// <summary>Darf der User das Item sehen? Unbekanntes Item oder unbekannter User → <c>false</c>.</summary>
    ValueTask<bool> CanSeeItemAsync(Guid userId, Guid itemId, CancellationToken cancellationToken);

    void InvalidateUser(Guid userId);

    void InvalidateItems(IReadOnlyCollection<Guid> itemIds);

    void InvalidateAll();
}

/// <summary>
/// Länder, für die es eine Tabelle <c>ContentRating</c> → <c>AgeRating</c> gibt (Auswahl <c>RatingCountry</c> einer
/// Bibliothek, <c>GET /libraries/rating-countries</c>). Bis Plan <c>m1-age</c> leer, der Plan registriert die echte
/// Umsetzung im Modul.
/// </summary>
public interface IRatingCountryCatalog
{
    /// <summary>ISO 3166-1 Alpha-2, aufsteigend sortiert.</summary>
    IReadOnlyList<string> Countries { get; }
}
