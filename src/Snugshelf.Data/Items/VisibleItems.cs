using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Data.Items;

/// <summary>
/// Der zentrale Filter für alles, was ein User von Items sieht (ARCHITECTURE §11, DATA_MODEL „Altersfreigabe“): Suche,
/// Hubs, Bilder, Behalten-Markierungen, Events. Direkt auf <c>db.Items</c> lesen nur die Klassen auf der Liste im
/// Architekturtest <c>ItemVisibilityTests</c> (Jobs, harte Löschung, Scan, Refresh, Admin-Sicht). Der Filter startet
/// deshalb am Kontext und nicht an einem <c>IQueryable&lt;Item&gt;</c>: Wer ihn nutzt, ruft <c>db.Items</c> nie selbst auf.
/// In einer Unterabfrage die Query vorher in eine Variable legen (<c>var items = db.VisibleItemsFor(viewer);</c>), EF
/// übersetzt den Aufruf in einem Lambda nicht.
/// </summary>
public static class VisibleItems
{
    /// <summary>
    /// Nicht entfernt, Bibliothek nicht im Löschen, Bibliothekszugriff (Admins: alle Bibliotheken), Altersfreigabe
    /// (<see cref="ItemViewer.MaxAge"/>, <see cref="ItemViewer.UnratedPolicy"/> gegen <see cref="Item.EffectiveAgeRating"/>,
    /// Admins ohne Grenze). Dieselbe Regel wie <see cref="ItemViewer.CanSee"/>, beide gleich halten.
    /// </summary>
    public static IQueryable<Item> VisibleItemsFor(this SnugshelfDbContext db, ItemViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        var visible = db.Items.AsNoTracking().Where(i => i.RemovedAt == null && db.Libraries.Any(l => l.Id == i.LibraryId && l.DeletingAt == null));
        if (viewer.IsAdmin)
            return visible;
        var libraries = viewer.LibraryIds.ToList();
        visible = visible.Where(i => libraries.Contains(i.LibraryId));
        if (viewer.MaxAge is not { } max)
            return visible;
        return viewer.UnratedPolicy == UnratedPolicy.Show
            ? visible.Where(i => i.EffectiveAgeRating == null || i.EffectiveAgeRating <= max)
            : visible.Where(i => i.EffectiveAgeRating != null && i.EffectiveAgeRating <= max);
    }
}
