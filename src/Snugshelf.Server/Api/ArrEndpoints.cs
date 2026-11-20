namespace Snugshelf.Server.Api;

/// <summary>
/// Andockstelle für den Plan <c>m1-arr</c> (M1 Welle 1): /integrations/arr (ARCHITECTURE §7) und Webhook POST /hooks/arr/{instanceId}. Schon im Host verdrahtet, damit der Plan
/// <c>SnugshelfHost</c> nicht anfassen muss.
/// </summary>
public static class ArrEndpoints
{
    public static RouteGroupBuilder MapArrEndpoints(this RouteGroupBuilder api) => api;
}
