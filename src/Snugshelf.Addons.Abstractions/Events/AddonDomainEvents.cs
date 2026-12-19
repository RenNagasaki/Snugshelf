namespace Snugshelf.Addons.Abstractions.Events;

/// <summary>Items of one library were purged (one event per committed batch).</summary>
public sealed record AddonItemPurged(IReadOnlyList<Guid> ItemIds, Guid LibraryId);

/// <summary>A library was deleted (after its last purge batch).</summary>
public sealed record AddonLibraryDeleted(Guid LibraryId);

/// <summary>A user was deleted.</summary>
public sealed record AddonUserDeleted(Guid UserId);

/// <summary>The identity of items changed (a match, a fix-match, a merge), so ids from external sources may differ.</summary>
public sealed record AddonItemIdentityChanged(Guid LibraryId, IReadOnlyList<Guid> ItemIds);
