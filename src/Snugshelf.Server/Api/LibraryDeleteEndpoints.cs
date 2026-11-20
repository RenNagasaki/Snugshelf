namespace Snugshelf.Server.Api;

/// <summary>
/// Andockstelle für den Plan <c>m1-metadata</c> (M1 Welle 1): DELETE /libraries/{id}, POST /libraries/{id}/cancel-delete. Schon im Host verdrahtet, damit der Plan
/// <c>SnugshelfHost</c> nicht anfassen muss.
/// </summary>
public static class LibraryDeleteEndpoints
{
    public static RouteGroupBuilder MapLibraryDeleteEndpoints(this RouteGroupBuilder api) => api;
}
