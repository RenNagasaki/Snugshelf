using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Settings;
using Snugshelf.Streaming.Playback;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>POST /channels/{id}/play</c> (LIVE_TV "API", wave 0d): checks user and device freshly like <c>decide</c>
/// (<see cref="PlaybackCaller"/>), the channel through <see cref="ILiveTvChannels.GetAsync"/>, then hands over to the
/// <see cref="IChannelPlayHandler"/> of the effective playback mode (<c>request.mode</c>, else the channel's, where
/// <see cref="ChannelPlayback.Default"/> follows <see cref="ServerSettings.LiveTvDefaultPlayback"/>); the last registered
/// handler of a mode wins, none answers 501.
/// </summary>
public static class ChannelPlayEndpoints
{
    public static RouteGroupBuilder MapChannelPlayEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/channels/{id:guid}/play", PlayAsync)
            .WithTags(ChannelEndpoints.Tag)
            .WithName("playChannel")
            .WithSummary("Tune in to a channel on the device of the access token. Live HLS answers live (viewer id and signed playlist URL), "
                + "client stitching answers stitch (the current program and the decide result of its session at the planned offset).")
            .WithDescription("The body is optional, every field too. mode overrides the effective playback mode, profile picks a live HLS profile, "
                + "deviceProfile is required for client stitching. 401 auth.token_revoked (user disabled, device revoked). "
                + "404 channel.not_found. 409 livetv.bitrate_limit (no profile below maxRemoteBitrate). "
                + "429 playback.limit_reached, livetv.capacity (no channel run can start). 501 request.not_implemented (the effective mode "
                + "is not available). 503 channel.schedule_pending (no program at the server time yet, a channel-schedule job is enqueued).")
            .RequireAuthorization()
            .Produces<ChannelPlayResponse>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status501NotImplemented)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return api;
    }

    private static async Task<Results<Ok<ChannelPlayResponse>, ProblemHttpResult>> PlayAsync(
        Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ChannelPlayRequest? request, ClaimsPrincipal user, HttpContext context,
        ItemService items, ILiveTvChannels channels, [FromServices] IEnumerable<IChannelPlayHandler> handlers, ServerSettingsService settings,
        IDbContextFactory<SnugshelfDbContext> contexts, NetworkPolicy network, CancellationToken cancellationToken)
    {
        var checkedCaller = await CheckCallerAsync(id, user, context, items, channels, contexts, network, cancellationToken);
        if (checkedCaller.Problem is { } problem)
            return problem;
        var caller = checkedCaller.Caller!;

        request ??= new ChannelPlayRequest();
        var mode = request.Mode ?? await EffectiveModeAsync(caller.Channel.Playback, settings, cancellationToken);
        if (handlers.LastOrDefault(h => h.Mode == mode) is not { } handler)
            return ApiProblem.NotImplemented();
        var result = await handler.PlayAsync(caller.Context(request), cancellationToken);
        return result.Succeeded ? TypedResults.Ok(result.Value!) : ChannelEndpoints.Problem(result);
    }

    /// <summary>
    /// The checks every tune-in runs before a play handler (<c>play</c> and the IPTV stream URL): user and device freshly
    /// through <see cref="PlaybackCaller"/>, the channel for the caller's view, and whether the client is remote.
    /// </summary>
    internal static async Task<(ChannelCaller? Caller, ProblemHttpResult? Problem)> CheckCallerAsync(
        Guid id, ClaimsPrincipal user, HttpContext context, ItemService items, ILiveTvChannels channels,
        IDbContextFactory<SnugshelfDbContext> contexts, NetworkPolicy network, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId || SnugshelfClaims.DeviceId(user) is not { } deviceId
            || SnugshelfClaims.IssuedAtMsOf(user) is not { } issuedAtMs)
            return (null, ApiProblem.NotSignedIn());
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            if ((await PlaybackCaller.CheckAsync(db, userId, deviceId, issuedAtMs, cancellationToken)).Failure is { } failure)
                return (null, PlaybackProblems.From(failure));
        }
        if (await ChannelEndpoints.ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return (null, ApiProblem.NotSignedIn());
        var channel = await channels.GetAsync(viewer, id, cancellationToken);
        if (!channel.Succeeded)
            return (null, ChannelEndpoints.Problem(channel));
        var isRemote = !network.IsLocal(context.Connection.RemoteIpAddress);
        return (new ChannelCaller(viewer, deviceId, issuedAtMs, isRemote, id, channel.Value!), null);
    }

    private static async Task<LiveTvPlayback> EffectiveModeAsync(ChannelPlayback playback, ServerSettingsService settings, CancellationToken cancellationToken) =>
        playback switch
        {
            ChannelPlayback.ClientStitching => LiveTvPlayback.ClientStitching,
            ChannelPlayback.LiveHls => LiveTvPlayback.LiveHls,
            _ => Enum.Parse<LiveTvPlayback>((await settings.GetAsync(cancellationToken)).LiveTvDefaultPlayback, ignoreCase: true),
        };
}

/// <summary>A caller that passed <see cref="ChannelPlayEndpoints.CheckCallerAsync"/> for one channel.</summary>
internal sealed record ChannelCaller(ItemViewer Viewer, Guid DeviceId, long IssuedAtMs, bool IsRemote, Guid ChannelId, ChannelView Channel)
{
    public ChannelPlayContext Context(ChannelPlayRequest request) => new(Viewer, DeviceId, IssuedAtMs, IsRemote, ChannelId, request);
}
