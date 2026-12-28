using Snugshelf.Addons.Abstractions.Security;

namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>
/// A user is about to be deleted (contract 1.8.0, <c>OnUserDeleting</c>); nothing of the user is gone yet. Store and secrets
/// are bound to the deletion transaction and close when the callback ends or runs out of time; a later call throws
/// <see cref="InvalidOperationException"/>. <see cref="Services"/> is the scope of the callback, not of the returned action.
/// </summary>
public sealed record AddonUserDeleting(Guid UserId, IAddonStore Store, IAddonSecrets Secrets, IServiceProvider Services)
{
    /// <summary>The time the callback has, in seconds.</summary>
    public const int MaxSeconds = 10;

    /// <summary>The time the returned <see cref="AddonAfterCommitAction"/> has, in seconds.</summary>
    public const int MaxAfterCommitSeconds = 30;
}

/// <summary>
/// Work after the commit of a user deletion (contract 1.8.0), for example revoking a token at its provider. Runs in the
/// background with <paramref name="services"/> of its own scope and at most <see cref="AddonUserDeleting.MaxAfterCommitSeconds"/>
/// seconds; a failure is reported and changes nothing. A server stop in between loses it.
/// </summary>
public delegate Task AddonAfterCommitAction(IServiceProvider services, CancellationToken cancellationToken);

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
