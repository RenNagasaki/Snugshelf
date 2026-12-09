using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Requests;

/// <summary>Shared request filters for the modules (D146).</summary>
public static class MediaRequestQueries
{
    /// <summary>Open requests: <c>Pending</c>, <c>Approved</c> or <c>Sent</c> (same set as <c>RequestAvailability.IsOpen</c>).</summary>
    public static IQueryable<MediaRequest> WhereOpen(this IQueryable<MediaRequest> requests) =>
        requests.Where(r => r.Status == MediaRequestStatus.Pending || r.Status == MediaRequestStatus.Approved || r.Status == MediaRequestStatus.Sent);
}
