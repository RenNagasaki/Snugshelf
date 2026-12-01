using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /guide</c> (LIVE_TV "API"): content programs of the visible channels in a window, <c>m6-schedule</c>; until then 501.</summary>
public static class GuideEndpoints
{
    public static RouteGroupBuilder MapGuideEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/guide", Guide)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("getGuide")
            .WithSummary("Content programs from from to to (UTC, at most 24 h) of the channels the user may see, or of channelIds; "
                + "fillers are folded into their content program.")
            .WithDescription("400 request.invalid (window missing, reversed or longer than 24 h).")
            .RequireAuthorization()
            .Produces<IReadOnlyList<GuideChannel>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static ProblemHttpResult Guide(DateTimeOffset from, DateTimeOffset to, [FromQuery] Guid[]? channelIds) => ApiProblem.NotImplemented();
}
