using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Snugshelf.Core.LiveTv;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /guide</c> (LIVE_TV "API"): content programs of the visible channels in a window through <see cref="ILiveTvChannels"/>.</summary>
public static class GuideEndpoints
{
    public static RouteGroupBuilder MapGuideEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/guide", GuideAsync)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("getGuide")
            .WithSummary("Content programs from from to to (UTC, at most 24 h) of the channels the user may see, or of channelIds; "
                + "fillers are folded into their content program.")
            .WithDescription("400 request.invalid (window missing, reversed or longer than 24 h).")
            .RequireAuthorization()
            .AddOpenApiOperationTransformer(ChannelIdsOptional)
            .Produces<IReadOnlyList<GuideChannel>>()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    // The request delegate generator marks a nullable array query parameter as required; binding still accepts it absent.
    private static Task ChannelIdsOptional(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.Parameters?.FirstOrDefault(p => p.Name == "channelIds") is OpenApiParameter channelIds)
            channelIds.Required = false;
        return Task.CompletedTask;
    }

    private static async Task<Results<Ok<IReadOnlyList<GuideChannel>>, StatusCodeHttpResult, ProblemHttpResult>> GuideAsync(DateTimeOffset from,
        DateTimeOffset to, [FromQuery] Guid[]? channelIds, HttpContext context, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken)
    {
        if (await ChannelEndpoints.ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        // An absent channelIds binds as an empty array; empty means all visible channels.
        var result = await channels.GuideAsync(viewer, from, to, channelIds is { Length: > 0 } ? channelIds : null, cancellationToken);
        return ChannelEndpoints.CachedOrProblem(context, result);
    }
}
