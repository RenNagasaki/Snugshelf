using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Items;

/// <summary>Id list of <c>GET /items/ids</c> (D157 (5)), sorted by id.</summary>
public sealed record ItemIdList(IReadOnlyList<Guid> Ids);

/// <summary>Delta sync of <c>GET /items</c> and <c>GET /items/{id}/children</c> (D157 (1) to (5), ARCHITECTURE section 7).</summary>
public sealed partial class ItemService
{
    public const string SyncResetRequiredCode = "sync.reset_required";

    private const string SyncResetRequiredMessage = "The caller's access changed or the database was restored after this sync point: walk the list again without updatedSince.";

    /// <summary>
    /// Fixed overlap of the sync point and of the reset rule (D157 (3), (4)): covers the save-to-commit lag of one transaction
    /// and backward clock steps up to this size. A constant, because the 410 rule needs the overlap the sync point was issued with.
    /// </summary>
    public static readonly TimeSpan SyncOverlap = TimeSpan.FromSeconds(60);

    /// <summary>Sync point for a request whose server time before the query was <paramref name="now"/>, cut to microseconds like the stamps.</summary>
    public static DateTimeOffset SyncPoint(DateTimeOffset now) => SnugshelfDbContext.TruncateToMicroseconds(now.ToUniversalTime() - SyncOverlap);

    /// <summary>
    /// 410 rule (D157 (4)): the walk that issued <paramref name="updatedSince"/> started before the viewer's last access change
    /// or restore, exactly when <c>updatedSince + overlap &lt; User.AccessChangedAt</c>.
    /// </summary>
    private static async Task<bool> ResetRequiredAsync(SnugshelfDbContext db, ItemViewer viewer, DateTimeOffset? updatedSince, CancellationToken cancellationToken)
    {
        if (updatedSince is not { } since)
            return false;
        var userId = viewer.UserId;
        var changedAt = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => (DateTimeOffset?)u.AccessChangedAt)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return changedAt is { } at && since + SyncOverlap < at;
    }

    /// <summary>
    /// Ids of every item the viewer may read, with the visibility and clip rule of <see cref="ListAsync"/> (admins without removed
    /// items), optionally of one library and kind, sorted by id, in one statement.
    /// </summary>
    public async Task<ItemIdList> IdsAsync(ItemViewer viewer, Guid? libraryId, ItemKind? kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var listed = kinds.WithFlag(ItemKindFlags.Listed);
        var items = Readable(db, viewer, includeRemoved: false).Where(i => listed.Contains(i.Kind));
        if (libraryId is { } library)
            items = items.Where(i => i.LibraryId == library);
        if (kind is { } wanted)
            items = items.Where(i => i.Kind == wanted);
        return new ItemIdList(await items.OrderBy(i => i.Id).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
    }
}
