namespace Snugshelf.Data.Collections;

/// <summary>
/// Members of a shared smart collection (D155 (s)): its saved grid filter evaluated against the library, as the system
/// sees it (no viewer). Deletion rules evaluate each smart collection once per matcher run through this. Implemented
/// in <c>Snugshelf.Metadata/Collections</c>, so Cleanup never references Metadata.
/// </summary>
public interface ISmartCollectionMembership
{
    /// <summary>Item ids of the movies and shows the filter of <paramref name="collectionId"/> matches; empty for an unknown or non-smart collection.</summary>
    Task<IReadOnlySet<Guid>> MemberItemIdsAsync(SnugshelfDbContext db, Guid collectionId, CancellationToken cancellationToken);
}
