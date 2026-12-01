using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>POST /channels/{id}/play</c> (LIVE_TV "API"): delegates to the <see cref="IChannelPlayHandler"/> of the effective
/// playback mode (<c>m6-stitch</c> and <c>m6-livehls</c> register one each); until then 501.
/// </summary>
public static class ChannelPlayEndpoints
{
    public static RouteGroupBuilder MapChannelPlayEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/channels/{id:guid}/play", Play)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("playChannel")
            .WithSummary("Tune in to a channel on the device of the access token. Live HLS answers live (viewer id and signed playlist URL), "
                + "client stitching answers stitch (the current program and the decide result of its session at the planned offset).")
            .WithDescription("mode overrides the effective playback mode, profile picks a live HLS profile, deviceProfile is required for client "
                + "stitching. 404 channel.not_found. 409 livetv.bitrate_limit (no profile below maxRemoteBitrate). "
                + "429 playback.limit_reached, livetv.capacity (no channel run can start).")
            .RequireAuthorization()
            .Produces<ChannelPlayResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static ProblemHttpResult Play(Guid id, ChannelPlayRequest request) => ApiProblem.NotImplemented();
}
