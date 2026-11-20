namespace Snugshelf.Server.Api;

/// <summary>
/// Andockstelle für den Plan <c>m1-scan</c> (M1 Welle 1): POST /libraries/{id}/scan. Schon im Host verdrahtet, damit der Plan
/// <c>SnugshelfHost</c> nicht anfassen muss.
/// </summary>
public static class LibraryScanEndpoints
{
    public static RouteGroupBuilder MapLibraryScanEndpoints(this RouteGroupBuilder api) => api;
}
