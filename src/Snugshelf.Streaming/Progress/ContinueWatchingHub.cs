using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;

namespace Snugshelf.Streaming.Progress;

/// <summary>
/// Hub „Weiterschauen“ (Platz 10, Plan <c>m3-progress</c>, M-1): sichtbare Items einer Art mit <see cref="ItemKindFlags.Progress"/> (D165) mit Fortsetzen-Punkt
/// (<c>PositionTicks &gt; 0</c>), nach <c>LastPlayedAt</c> absteigend (enthält <c>LastResumedAt</c>), dann Id. Ein gesehenes
/// Item, das erneut über <c>ResumeMinSeconds</c> angespielt wird, steht ebenfalls darin (wie Plex). Index
/// <c>UserItemState(UserId, LastPlayedAt)</c>. With <see cref="HomeContext.LibraryId"/> only items of that library.
/// </summary>
public sealed class ContinueWatchingHub(IItemKinds kinds) : IHomeHub
{
    public const string Key = "continue-watching";

    public int Order => 10;

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var items = await ItemsAsync(db, kinds, viewer, context, cancellationToken).ConfigureAwait(false);
        return items.Count == 0 ? [] : [new HomeHubResult(Key, null, items)];
    }

    /// <summary>Die Items des Hubs in Reihenfolge (auch für „Nächste Folge“, das deren Serien auslässt).</summary>
    public static async Task<IReadOnlyList<Guid>> ItemsAsync(
        SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(context);
        var userId = viewer.UserId;
        var limit = context.Limit;
        var visible = context.InLibrary(db.VisibleItemsFor(viewer));
        var progress = kinds.WithFlag(ItemKindFlags.Progress);
        return await (from s in db.UserItemStates.AsNoTracking()
                      join i in visible on s.ItemId equals i.Id
                      where s.UserId == userId && s.PositionTicks > 0 && progress.Contains(i.Kind)
                      orderby s.LastPlayedAt == null, s.LastPlayedAt descending, s.ItemId descending
                      select s.ItemId)
            .Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
    }
}
