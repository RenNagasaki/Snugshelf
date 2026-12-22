using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Requests;

/// <summary>A held title in one quality (D148), next to open requests in <see cref="RequestAvailability.Of"/>.</summary>
public sealed record HeldTitle(bool Is4K, Guid ServiceId, string EntryKey, IReadOnlyList<int>? Seasons);

/// <summary>
/// The titles services already hold (D148, decision 7 of plan <c>m8-ext-requests-managers</c>), implemented in
/// <c>Snugshelf.Integrations</c> over the request backends: only holdings of active request-backend services count, matched
/// by (provider, key) of the title's catalogue id and of the alternate ids the service's backend declares for the content
/// kind, with the quality the backend derives on read. Each list is ordered by entry key (ordinal), then service id.
/// </summary>
public interface IHeldTitles
{
    /// <summary>Held titles per (kind, catalogue id), by the catalogue id only (Discover cards and wishes).</summary>
    Task<IReadOnlyDictionary<(DiscoverKind Kind, CatalogueId CatalogueId), IReadOnlyList<HeldTitle>>> HeldAsync(
        IReadOnlyCollection<(DiscoverKind Kind, CatalogueId CatalogueId)> keys, CancellationToken cancellationToken);

    /// <summary>Held titles of one title, by its catalogue id or one of its <paramref name="alternateIds"/> (provider id to key).</summary>
    Task<IReadOnlyList<HeldTitle>> HeldForTitleAsync(
        DiscoverKind kind, CatalogueId catalogueId, IReadOnlyDictionary<string, string>? alternateIds, CancellationToken cancellationToken);
}
