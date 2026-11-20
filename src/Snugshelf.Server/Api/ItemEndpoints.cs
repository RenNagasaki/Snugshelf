namespace Snugshelf.Server.Api;

/// <summary>
/// Andockstelle für den Plan <c>m1-metadata</c> (M1 Welle 1): /items (lesen, refresh, match, purge) und GET /libraries/{id}/unmatched (Fix-Match). Schon im Host verdrahtet, damit der Plan
/// <c>SnugshelfHost</c> nicht anfassen muss.
/// </summary>
public static class ItemEndpoints
{
    public static RouteGroupBuilder MapItemEndpoints(this RouteGroupBuilder api) => api;
}
