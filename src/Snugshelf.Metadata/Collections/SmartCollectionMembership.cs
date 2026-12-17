using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Collections;
using Snugshelf.Data.Items;

namespace Snugshelf.Metadata.Collections;

/// <summary>
/// <see cref="ISmartCollectionMembership"/> (D155 (s)): the saved filter of a shared smart collection over the system view
/// of its library (<c>VisibleItemsFor(ItemViewer.Admin(Guid.Empty))</c>, no age limit, no user state). Personal
/// collections never act in deletion rules, so they answer empty like unknown ones.
/// </summary>
public sealed class SmartCollectionMembership(IItemKinds kinds) : ISmartCollectionMembership
{
    public async Task<IReadOnlySet<Guid>> MemberItemIdsAsync(SnugshelfDbContext db, Guid collectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var collection = await db.Collections.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == collectionId && c.Kind == CollectionKind.Smart && c.OwnerUserId == null, cancellationToken).ConfigureAwait(false);
        if (collection is null)
            return new HashSet<Guid>();
        var system = ItemViewer.Admin(Guid.Empty);
        var members = await CollectionMembers.RestrictAsync(db, kinds, system, db.VisibleItemsFor(system), collection, null, cancellationToken).ConfigureAwait(false);
        return (await members.Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
    }
}
