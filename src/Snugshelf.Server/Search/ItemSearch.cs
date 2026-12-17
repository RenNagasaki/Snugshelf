using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Search;
using Snugshelf.Metadata.Items;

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
    /// IDs der besten Treffer, die <paramref name="viewer"/> sehen darf, in der Reihenfolge der Antwort: listed top-level titles
    /// (movies, shows), mit <paramref name="episodes"/> nur listed series entries (D124, getrennte Gruppen der Antwort, D165).
    /// </summary>
    public static async Task<List<Guid>> FindAsync(SnugshelfDbContext db, ISearchIndex index, IItemKinds kinds, ItemViewer viewer, string query, int limit,
        bool episodes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        var wanted = episodes ? kinds.ListedWithRole(ItemKindRole.SeriesEntry) : kinds.ListedTopLevel();
        var visible = db.VisibleItemsFor(viewer).Where(i => wanted.Contains(i.Kind));
        return await visible.Join(index.Match(db, query), i => i.Id, h => h.ItemId, (i, h) => new { i.Id, i.SortKey, h.Rank })
            .OrderByDescending(x => x.Rank).ThenBy(x => x.SortKey).ThenBy(x => x.Id)
            .Take(limit).Select(x => x.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}
