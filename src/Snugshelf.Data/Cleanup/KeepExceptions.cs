using Microsoft.EntityFrameworkCore;

namespace Snugshelf.Data.Cleanup;

/// <summary>Woher eine Behalten-Markierung wirkt (D106 (4)).</summary>
public enum KeepSource
{
    /// <summary>Am Item selbst.</summary>
    Own,

    /// <summary>An einem Vorfahren (gilt für alle Kinder).</summary>
    Ancestor,

    /// <summary>An einem Nachkommen (ein behaltenes Kind hält Staffel und Serie auf).</summary>
    Descendant,
}

/// <summary>Eine wirksame Ausnahme für ein Item: woher, ob ein Admin-Schutz dabei ist, und welche User markiert haben (nur für Admins).</summary>
public sealed record KeepException(KeepSource Source, bool Locked, IReadOnlyList<Guid> UserIds);

/// <summary>
/// Behalten-Markierungen als Ausnahme (DELETION_RULES §Ausnahmen, D106 (4)): Eine Markierung gilt für das Item, seine
/// Nachkommen und blockiert jeden Vorfahren. Abgelaufene zählen nicht, die gesperrter User nicht (außer <c>Locked</c>:
/// der Admin-Schutz gehört dem Server und zählt immer). Genutzt von der Auswertung (<c>m4-rules</c>) und der erneuten
/// Prüfung vor dem Löschen (<c>m4-candidates</c>), damit beide dieselbe Regel haben.
/// </summary>
public interface IKeepExceptions
{
    /// <summary>Je Item aus <paramref name="itemIds"/> die stärkste Ausnahme (<see cref="KeepSource.Own"/> vor den anderen), Items ohne fehlen.</summary>
    Task<IReadOnlyDictionary<Guid, KeepException>> FindAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds, DateTimeOffset now,
        CancellationToken cancellationToken);
}

public sealed class KeepExceptions : IKeepExceptions
{
    public async Task<IReadOnlyDictionary<Guid, KeepException>> FindAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(itemIds);
        var result = new Dictionary<Guid, KeepException>();
        if (itemIds.Count == 0)
            return result;
        var tree = await ItemHierarchy.LoadAsync(db, itemIds, cancellationToken).ConfigureAwait(false);
        var all = tree.All.ToList();
        var marks = await (from mark in db.KeepMarks
                           join user in db.Users on mark.UserId equals user.Id
                           where all.Contains(mark.ItemId) && (mark.ExpiresAt == null || mark.ExpiresAt > now) && (mark.Locked || !user.Disabled)
                           select new { mark.ItemId, mark.UserId, mark.Locked })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (marks.Count == 0)
            return result;
        var byItem = marks.GroupBy(m => m.ItemId).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var id in itemIds.Distinct())
        {
            var found = new List<(KeepSource Source, Guid ItemId)>();
            if (byItem.ContainsKey(id))
                found.Add((KeepSource.Own, id));
            found.AddRange(tree.Ancestors(id).Where(byItem.ContainsKey).Select(a => (KeepSource.Ancestor, a)));
            found.AddRange(tree.Descendants(id).Where(byItem.ContainsKey).Select(d => (KeepSource.Descendant, d)));
            if (found.Count == 0)
                continue;
            var rows = found.SelectMany(f => byItem[f.ItemId]).ToList();
            result[id] = new KeepException(found.Min(f => f.Source), rows.Any(r => r.Locked), [.. rows.Select(r => r.UserId).Distinct()]);
        }
        return result;
    }
}
