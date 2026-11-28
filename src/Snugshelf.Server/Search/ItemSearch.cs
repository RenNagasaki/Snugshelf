using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Search;

namespace Snugshelf.Server.Search;

/// <summary>
/// Sofortsuche (ARCHITECTURE §7 „Suche“, §8, Plan <c>m2-search</c>): Treffer aus <see cref="ISearchIndex"/>, verknüpft mit
/// <c>db.VisibleItemsFor(viewer)</c> (entfernte Items, Bibliotheken im Löschen, Zugriff und Altersfreigabe), Filme, Serien
/// und Episoden (getrennt, D124) ohne Staffeln, nach Rang, bei Gleichstand nach <see cref="Item.SortKey"/>. Ohne DI-Registrierung: braucht
/// nur Kontext, Index und Sicht, der Endpunkt reicht sie herein.
/// </summary>
public static class ItemSearch
{
    public const int MinQueryLength = 2;

    public const int MaxQueryLength = 100;

    public const int DefaultLimit = 20;

    public const int MaxLimit = 50;

    /// <summary>Getrimmter Suchbegriff, oder <c>null</c>, wenn er nicht 2 bis 100 Zeichen lang ist.</summary>
    public static string? ValidQuery(string? query)
    {
        var trimmed = query?.Trim();
        return trimmed is { Length: >= MinQueryLength and <= MaxQueryLength } ? trimmed : null;
    }

    /// <summary><paramref name="limit"/> auf 1 bis <see cref="MaxLimit"/>, ohne Angabe <see cref="DefaultLimit"/>.</summary>
    public static int Limit(int? limit) => Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);

    /// <summary>
    /// IDs der besten Treffer, die <paramref name="viewer"/> sehen darf, in der Reihenfolge der Antwort: Filme und Serien,
    /// mit <paramref name="episodes"/> nur Episoden (D124, getrennte Gruppen der Antwort).
    /// </summary>
    public static async Task<List<Guid>> FindAsync(SnugshelfDbContext db, ISearchIndex index, ItemViewer viewer, string query, int limit,
        bool episodes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(viewer);
        var visible = episodes
            ? db.VisibleItemsFor(viewer).Where(i => i.Kind == ItemKind.Episode)
            : db.VisibleItemsFor(viewer).Where(i => i.Kind == ItemKind.Movie || i.Kind == ItemKind.Show);
        return await visible.Join(index.Match(db, query), i => i.Id, h => h.ItemId, (i, h) => new { i.Id, i.SortKey, h.Rank })
            .OrderByDescending(x => x.Rank).ThenBy(x => x.SortKey).ThenBy(x => x.Id)
            .Take(limit).Select(x => x.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}
