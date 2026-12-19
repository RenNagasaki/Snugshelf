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
    /// Dieselbe Regel wie <c>VisibleItemsFor</c> für ein einzelnes Item, im Speicher (Events, Cache): Bibliothekszugriff,
    /// dann die Altersfreigabe. Ohne <see cref="MaxAge"/> keine Grenze, sonst <paramref name="effectiveAgeRating"/> ≤
    /// <see cref="MaxAge"/>, ein Item ohne Stufe nach <see cref="UnratedPolicy"/>. Admins ohne beides.
    /// </summary>
    public bool CanSee(Guid libraryId, int? effectiveAgeRating)
    {
        if (IsAdmin)
            return true;
        return LibraryIds.Contains(libraryId) && AllowsRating(effectiveAgeRating);
    }

    /// <summary>The rating part of <see cref="CanSee"/> alone (also for channels): no limit without <see cref="MaxAge"/>.</summary>
    public bool AllowsRating(int? ageRating)
    {
        if (MaxAge is not { } max)
            return true;
        return ageRating is { } age ? age <= max : UnratedPolicy == UnratedPolicy.Show;
    }
}

/// <summary>Die Stufen der Altersfreigabe (Glossar „Altersfreigabe“): <c>AgeRating</c>, <c>MaxAge</c>.</summary>
public static class AgeRatingStages
{
    public static IReadOnlyList<int> All { get; } = [0, 6, 12, 16, 18];

    public static bool IsValid(int value) => value is 0 or 6 or 12 or 16 or 18;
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
    /// <paramref name="allowAdmin"/> <c>false</c>: the view of a principal that is not admin although the DB role may be
    /// (API key, a JWT issued before a promotion, D138). A DB admin then gets every library that is not being deleted with
    /// the own age settings and <see cref="ItemViewer.IsAdmin"/> <c>false</c>; other users their normal view.
    /// <c>true</c> is <see cref="GetViewerAsync(Guid, CancellationToken)"/>. The default fails closed (an admin view
    /// without libraries) for test doubles; the real cache overrides it.
    /// </summary>
    async ValueTask<ItemViewer?> GetViewerAsync(Guid userId, bool allowAdmin, CancellationToken cancellationToken)
    {
        var viewer = await GetViewerAsync(userId, cancellationToken).ConfigureAwait(false);
        return allowAdmin || viewer is not { IsAdmin: true } ? viewer : viewer with { IsAdmin = false };
    }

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
/// Bibliothek, <c>GET /libraries/rating-countries</c>). Umsetzung <c>Metadata/AgeRatings/AgeRatingTables</c>, im
/// Metadaten-Modul registriert (der Host registriert vorher eine leere Liste).
/// </summary>
public interface IRatingCountryCatalog
{
    /// <summary>ISO 3166-1 Alpha-2, aufsteigend sortiert.</summary>
    IReadOnlyList<string> Countries { get; }
}
