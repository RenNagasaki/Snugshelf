using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Data.LiveTv;

/// <summary>
/// The one clip filter (LIVE_TV "Wave 0b additions", wave 0c item): clips of a library and with a tag, applied to an item source the
/// caller has already scoped by visibility (<c>VisibleItemsFor</c>), so this class never reads <c>db.Items</c> itself.
/// Used by the clip read API (<c>m6-clips</c>) and by filler picks and the channel rating (<c>m6-schedule</c>).
/// </summary>
public static class ClipQueries
{
    /// <summary>
    /// Not removed clips of <paramref name="items"/> (kinds with <see cref="ItemKindFlags.FillerCapable"/>, D165), optionally only of <paramref name="libraryId"/> and only those
    /// carrying <paramref name="normalizedTag"/> (already through <c>ClipTags.Normalize</c>; compared ordinal).
    /// </summary>
    public static IQueryable<Item> Matching(IQueryable<Item> items, IQueryable<ClipTag> tags, IItemKinds kinds, Guid? libraryId, string? normalizedTag)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(kinds);
        var fillers = kinds.WithFlag(ItemKindFlags.FillerCapable);
        var clips = items.Where(i => fillers.Contains(i.Kind) && i.RemovedAt == null);
        if (libraryId is { } library)
            clips = clips.Where(i => i.LibraryId == library);
        if (normalizedTag is not null)
            clips = clips.Where(i => tags.Any(t => t.ItemId == i.Id && t.Tag == normalizedTag));
        return clips;
    }
}
