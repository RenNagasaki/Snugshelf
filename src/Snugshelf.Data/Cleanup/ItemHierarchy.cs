using Microsoft.EntityFrameworkCore;

namespace Snugshelf.Data.Cleanup;

/// <summary>
/// Vorfahren und Nachkommen einer Item-Menge (Serie → Staffel → Episode, zwei Ebenen), in wenigen Abfragen geladen.
/// Grundlage der Ebenen-Regeln der Lösch-Regeln (D106 (4)): Ausnahmen und Kandidaten. Liest <c>Item</c> direkt, auch
/// entfernte (Eintrag in <c>ItemVisibilityTests</c>), weil es nur um die Struktur geht.
/// </summary>
public sealed class ItemHierarchy
{
    private const int Levels = 2;

    private readonly Dictionary<Guid, Guid?> _parents;

    private ItemHierarchy(Dictionary<Guid, Guid?> parents) => _parents = parents;

    /// <summary>Alle geladenen Items: die Ausgangsmenge, ihre Vorfahren und Nachkommen.</summary>
    public IReadOnlyCollection<Guid> All => _parents.Keys;

    public static async Task<ItemHierarchy> LoadAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(itemIds);
        var parents = new Dictionary<Guid, Guid?>();
        var up = itemIds.Distinct().ToList();
        for (var level = 0; level <= Levels && up.Count > 0; level++)
        {
            var rows = await db.Items.Where(i => up.Contains(i.Id)).Select(i => new { i.Id, i.ParentId }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
                parents[row.Id] = row.ParentId;
            up = [.. rows.Where(r => r.ParentId is { } p && !parents.ContainsKey(p)).Select(r => r.ParentId!.Value).Distinct()];
        }
        var down = itemIds.Distinct().ToList();
        for (var level = 0; level < Levels && down.Count > 0; level++)
        {
            var rows = await db.Items.Where(i => i.ParentId != null && down.Contains(i.ParentId.Value)).Select(i => new { i.Id, i.ParentId })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            down = [];
            foreach (var row in rows.Where(r => !parents.ContainsKey(r.Id)))
            {
                parents[row.Id] = row.ParentId;
                down.Add(row.Id);
            }
        }
        return new ItemHierarchy(parents);
    }

    public Guid? Parent(Guid item) => _parents.TryGetValue(item, out var parent) ? parent : null;

    /// <summary>Eltern, Großeltern (nächster zuerst).</summary>
    public IEnumerable<Guid> Ancestors(Guid item)
    {
        for (var p = Parent(item); p is { } current; p = Parent(current))
            yield return current;
    }

    /// <summary>Kinder und Enkel (soweit geladen).</summary>
    public IEnumerable<Guid> Descendants(Guid item) => _parents.Keys.Where(k => k != item && Ancestors(k).Contains(item));
}
