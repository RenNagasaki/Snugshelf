using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Requests;

/// <summary>Shared request filters for the modules (D146).</summary>
public static class MediaRequestQueries
{
    /// <summary>Open requests: <c>Pending</c>, <c>Approved</c> or <c>Sent</c> (same set as <c>RequestAvailability.IsOpen</c>).</summary>
    public static IQueryable<MediaRequest> WhereOpen(this IQueryable<MediaRequest> requests) =>
        requests.Where(r => r.Status == MediaRequestStatus.Pending || r.Status == MediaRequestStatus.Approved || r.Status == MediaRequestStatus.Sent);

    /// <summary>Requests of one title: kind and catalogue id (D166).</summary>
    public static IQueryable<MediaRequest> WhereTitle(this IQueryable<MediaRequest> requests, DiscoverKind kind, CatalogueId catalogueId)
    {
        var (provider, key) = (catalogueId.Provider, catalogueId.Key);
        return requests.Where(r => r.Kind == kind && r.CatalogueProvider == provider && r.CatalogueKey == key);
    }
}
