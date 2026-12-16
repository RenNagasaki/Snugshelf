using Snugshelf.Core.Requests;
using Snugshelf.Server.Api;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>The own requests of a viewer, newest first, as <c>listRequests</c> with <c>scope=mine</c> answers them.</summary>
public static class OwnRequests
{
    public static async Task<RequestPage?> PageAsync(IRequestService requests, Guid userId, bool isAdmin, int page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return (await requests.ListAsync(new RequestActor(userId, isAdmin), RequestScope.Mine, null, page, cancellationToken).ConfigureAwait(false)).Value;
    }

    /// <summary>Every own request of the viewer, read page by page.</summary>
    public static async Task<IReadOnlyList<RequestView>> AllAsync(IRequestService requests, Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        var all = new List<RequestView>();
        for (var number = 1; ; number++)
        {
            if (await PageAsync(requests, userId, isAdmin, number, cancellationToken).ConfigureAwait(false) is not { Items.Count: > 0 } page)
                return all;
            all.AddRange(page.Items);
            if (all.Count >= page.Total)
                return all;
        }
    }
}
