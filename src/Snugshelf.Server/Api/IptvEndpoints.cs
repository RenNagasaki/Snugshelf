using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Iptv;
using Snugshelf.Streaming.LiveTv.Runs;
using Snugshelf.Streaming.Playback;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/iptv</c> (work package m6-iptv, Scope 1): M3U channel list, XMLTV guide, stream tune-in and channel logo for IPTV
/// clients. Anonymous for the framework; <see cref="IptvKeyFilter"/> accepts only an API key, in the header or in
/// <c>api_key</c>, and makes its principal the request user, so the handlers read <see cref="HttpContext.User"/> (bound
/// parameters were bound before the filter ran). Every URL is absolute (<see cref="IptvUrls"/>) and carries the key.
/// </summary>
public static class IptvEndpoints
{
    public const string Tag = "iptv";

    private const string NoStore = "private, no-store";
    private const string LogoCacheControl = "private, max-age=31536000, immutable";
    private const string KeyErrors = "401 auth.unauthorized (no key, a JWT alone, an unknown or malformed key), auth.api_key_invalid. "
        + "429 auth.too_many_attempts (with Retry-After).";

    public static RouteGroupBuilder MapIptvEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var iptv = api.MapGroup("/iptv").WithTags(Tag)
            .AllowAnonymous()
            .AddEndpointFilter<IptvKeyFilter>()
            .AddOpenApiOperationTransformer(ApiKeyParameter)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        iptv.MapGet("/channels.m3u", PlaylistAsync)
            .WithName("getIptvPlaylist")
            .WithSummary("M3U channel list of every channel the key's user may see, by number, with absolute stream, logo and guide URLs carrying the key.")
            .WithDescription(KeyErrors)
            .Produces<string>(StatusCodes.Status200OK, "audio/x-mpegurl");
        iptv.MapGet("/guide.xml", GuideAsync)
            .WithName("getIptvGuide")
            .WithSummary("XMLTV guide of the visible channels from now - 1 h to now + LiveTv:HorizonHours (UTC times, yyyyMMddHHmmss +0000).")
            .WithDescription(KeyErrors)
            .Produces<string>(StatusCodes.Status200OK, "application/xml");
        iptv.MapGet("/channels/{id:guid}/stream.m3u8", TuneAsync)
            .WithName("tuneIptvChannel")
            .WithSummary("Tune in as live HLS whatever the channel's playback mode and answer 302 to the absolute live playlist URL of the key device's viewer. "
                + "The same key and channel reuse the viewer; another channel replaces the device's session.")
            .WithDescription(KeyErrors + " 401 auth.token_revoked (user disabled, device revoked). 404 channel.not_found. 409 livetv.bitrate_limit. "
                + "429 playback.limit_reached, livetv.capacity. 503 channel.schedule_pending.")
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status302Found)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        iptv.MapGet("/channels/{id:guid}/logo", LogoAsync)
            .WithName("getIptvChannelLogo")
            .WithSummary("The logo image of a visible channel; v is the logo hash from the M3U or XMLTV. Cache-Control: private, max-age=31536000, immutable.")
            .WithDescription(KeyErrors + " 404 channel.not_found (no access, no logo or a stale hash).")
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: "image/png", additionalContentTypes: ["image/webp"])
            .ProducesProblem(StatusCodes.Status404NotFound);
        // The SPA fallback also takes HEAD on API paths, so without this a HEAD would be 404; a probe never tunes in.
        api.MapMethods("/iptv/channels/{id:guid}/stream.m3u8", [HttpMethods.Head], HeadNotAllowed)
            .AllowAnonymous()
            .ExcludeFromDescription();
        return api;
    }

    private static ProblemHttpResult HeadNotAllowed(HttpContext context)
    {
        context.Response.Headers.Allow = HttpMethods.Get;
        return ApiProblem.Create(StatusCodes.Status405MethodNotAllowed, ProblemCodes.MethodNotAllowed, "Method not allowed.");
    }

    private static Task ApiKeyParameter(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = IptvKeyFilter.QueryParameter,
            In = ParameterLocation.Query,
            Required = false,
            Description = "API key, for clients that cannot send Authorization: Bearer. The header wins when both are present.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
        });
        return Task.CompletedTask;
    }

    private static async Task<Results<ContentHttpResult, ProblemHttpResult>> PlaylistAsync(
        HttpContext context, ItemService items, ILiveTvChannels channels, SnugshelfSettings settings, CancellationToken cancellationToken)
    {
        if (await ChannelEndpoints.ViewerAsync(context.User, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var list = await channels.ListAsync(viewer, cancellationToken);
        var text = IptvPlaylistWriter.Write(list.Select(c => new IptvChannel(c.Id, c.Number, c.Name, IptvGuideReader.LogoHashOf(c.LogoUrl))),
            Urls(context, settings));
        context.Response.Headers.CacheControl = NoStore;
        return TypedResults.Text(text, "audio/x-mpegurl", Encoding.UTF8);
    }

    private static async Task<Results<PushStreamHttpResult, ProblemHttpResult>> GuideAsync(
        HttpContext context, ItemService items, IItemKinds kinds, ILiveTvChannels channels, SnugshelfSettings settings, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (await ChannelEndpoints.ViewerAsync(context.User, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var guide = await IptvGuideReader.ReadAsync(channels, items, kinds, viewer, time.GetUtcNow(), settings.LiveTv.HorizonHours, cancellationToken);
        if (!guide.Succeeded)
            return ChannelEndpoints.Problem(guide);
        var urls = Urls(context, settings);
        context.Response.Headers.CacheControl = NoStore;
        return TypedResults.Stream(
            stream => XmltvWriter.WriteAsync(stream, guide.Value!.Channels, guide.Value.Programmes, urls, cancellationToken),
            "application/xml; charset=utf-8");
    }

    private static async Task<Results<RedirectHttpResult, ProblemHttpResult>> TuneAsync(
        Guid id, HttpContext context, ItemService items, ILiveTvChannels channels, LiveIptvTuneIn tuneIn, SnugshelfSettings settings,
        IDbContextFactory<SnugshelfDbContext> contexts, NetworkPolicy network, CancellationToken cancellationToken)
    {
        var checkedCaller = await ChannelPlayEndpoints.CheckCallerAsync(id, context.User, context, items, channels, contexts, network, cancellationToken);
        if (checkedCaller.Problem is { } problem)
            return problem;
        var play = await tuneIn.TuneAsync(checkedCaller.Caller!.Context(new ChannelPlayRequest()), cancellationToken);
        if (!play.Succeeded)
            return ChannelEndpoints.Problem(play);
        context.Response.Headers.CacheControl = NoStore;
        return TypedResults.Redirect(Urls(context, settings).FromBase(play.Value!.Url));
    }

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> LogoAsync(
        Guid id, string? v, HttpContext context, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(context.User) is not { } userId
            || await ChannelEndpoints.ViewerAsync(context.User, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var channel = await channels.GetAsync(viewer, id, cancellationToken);
        if (!channel.Succeeded)
            return ChannelEndpoints.Problem(channel);
        if (string.IsNullOrEmpty(v))
            return ApiProblem.Create(StatusCodes.Status404NotFound, LiveTvErrors.ChannelNotFound, "Channel not found.");
        var logo = await channels.OpenLogoAsync(userId, id, v, cancellationToken);
        if (logo.Value is not { } file)
            return ChannelEndpoints.Problem(logo);
        context.Response.Headers.CacheControl = LogoCacheControl;
        return TypedResults.PhysicalFile(file.Path, file.ContentType);
    }

    private static IptvUrls Urls(HttpContext context, SnugshelfSettings settings) =>
        IptvUrls.From(context.Request, settings.Http.BaseUrl, IptvKeyFilter.KeyOf(context));
}
