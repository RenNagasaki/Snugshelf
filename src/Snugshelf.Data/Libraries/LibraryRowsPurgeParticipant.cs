using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;

namespace Snugshelf.Data.Libraries;

/// <summary>
/// Library deletion (D53, D155): rows that hang on the library itself, not on an item: manual and smart collections of
/// the library (with their memberships). Runs in the final batch, which also comes for a library without items. Never
/// refuses. YouTube rows belong to the user's account link, not to a library (D164), so they stay.
/// </summary>
public sealed class LibraryRowsPurgeParticipant : IItemPurgeParticipant
{
    public string Module => "library";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        if (batch.Reason != PurgeReason.LibraryDelete || !batch.IsFinal)
            return counters;
        var libraryId = batch.LibraryId;
        var collections = db.Collections.Where(c => c.LibraryId == libraryId && c.Kind != CollectionKind.Provider).Select(c => c.Id);
        await db.ItemCollections.Where(m => collections.Contains(m.CollectionId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var deletedCollections = await db.Collections.Where(c => c.LibraryId == libraryId && c.Kind != CollectionKind.Provider)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deletedCollections > 0)
            counters["library.collections"] = deletedCollections;
        return counters;
    }
}
