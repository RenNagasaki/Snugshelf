using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Playback;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /activity</c>: offene Sessions für die Admin-Seite „Aktivität“ über <see cref="IActiveSessions"/> (D81, M-6).</summary>
public static class ActivityEndpoints
{
    public static RouteGroupBuilder MapActivityEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/activity", (IActiveSessions sessions) =>
                TypedResults.Ok<IReadOnlyList<ActivityView>>([.. sessions.Snapshot().Select(ActivityView.From)]))
            .WithTags("Admin")
            .WithName("listActivity")
            .WithSummary("Open playback sessions (active and dormant) with mode, reasons and position, without client addresses.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }
}
