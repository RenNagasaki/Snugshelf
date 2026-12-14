namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>
/// A user is being deleted; the user-scoped rows are already gone. The callback runs inside the core transaction: an
/// exception rolls the deletion back and the request answers 409 <c>addon.failed</c>.
/// </summary>
public sealed record AddonUserDeletion(Guid UserId, IAddonStore Store, IServiceProvider Services);

/// <summary>
/// Items of one library are being purged; their item-scoped rows are already gone. The callback runs inside the core
/// transaction: an exception rolls the purge back and the job fails with <c>addon.failed</c>.
/// </summary>
public sealed record AddonItemPurge(IReadOnlyList<Guid> ItemIds, Guid LibraryId, IAddonStore Store, IServiceProvider Services);

/// <summary>
/// A source item is being merged into a target item; the store rows already followed the merge policies. The callback
/// runs inside the core transaction: an exception rolls the merge back.
/// </summary>
public sealed record AddonItemMerge(Guid SourceItemId, Guid TargetItemId, IAddonStore Store, IServiceProvider Services);
