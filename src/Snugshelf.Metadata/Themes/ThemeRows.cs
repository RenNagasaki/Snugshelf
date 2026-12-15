using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Themes;

/// <summary>
/// The theme variant a user hears per movie or show (<see cref="ThemeSelection"/> over the item's rows, D162).
/// <c>owners</c> maps each visible movie or show to its original language; callers read it with their visibility filter.
/// </summary>
public static class ThemeRows
{
    public static async Task<Dictionary<Guid, ItemTheme>> SelectedAsync(
        SnugshelfDbContext db, IReadOnlyDictionary<Guid, string?> owners, ItemViewerContext viewer, IReadOnlyList<string> sourceOrder,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(viewer);
        var selected = new Dictionary<Guid, ItemTheme>();
        if (owners.Count == 0)
            return selected;
        var ids = owners.Keys.ToList();
        var rows = await db.ItemThemes.AsNoTracking().Where(t => ids.Contains(t.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var group in rows.GroupBy(t => t.ItemId))
        {
            if (ThemeSelection.Select(group, owners[group.Key], viewer.Language, viewer.ThemeOwnLanguage, sourceOrder) is { } row)
                selected[group.Key] = row;
        }
        return selected;
    }
}
