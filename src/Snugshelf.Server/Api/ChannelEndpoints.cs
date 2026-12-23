using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.LiveTv.Schedule.Api;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/channels</c> (LIVE_TV "API"): channels, schedule, reset, logo and <c>now</c> through <see cref="ILiveTvChannels"/>
/// (<c>m6-schedule</c>), audio track pins through <see cref="IChannelAudioPins"/> (D143); the caller's view comes from <c>ItemService.ViewerAsync</c> like <c>/playlists</c>. Signed in
/// through the group; the logo GET is anonymous with a signed URL like <c>/images</c>. A field path of a validation error
/// is in the problem extension <c>field</c>. A second group <c>/livetv</c> holds only the editor reads (options and the
/// editor user directory).
/// </summary>
public static class ChannelEndpoints
{
    public const string Tag = "livetv";

    public static RouteGroupBuilder MapChannelEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var channels = api.MapGroup("/channels").WithTags(Tag)
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        channels.MapGet("/", ListAsync)
            .WithName("listChannels")
            .WithSummary("Channels the user may see, by number, each with the running and the next content program.")
            .Produces<IReadOnlyList<ChannelSummary>>()
            .Produces(StatusCodes.Status304NotModified);
        channels.MapPost("/", CreateAsync)
            .WithName("createChannel")
            .WithSummary("Create a channel. Without number the next free one, without timeZone LiveTv:DefaultTimeZone.")
            .WithDescription("400 request.invalid. 403 channel.create_forbidden (not an admin and not allowed by liveTvCreators and "
                + "canCreateChannels). 409 channel.number_taken.")
            .Produces<ChannelView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
        channels.MapGet("/{id:guid}", GetAsync)
            .WithName("getChannel")
            .WithSummary("A channel with canEdit and its logo URL signed for the caller.")
            .WithDescription("404 channel.not_found (also for a channel the caller may not see).")
            .Produces<ChannelView>()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPatch("/{id:guid}", UpdateAsync)
            .WithName("updateChannel")
            .WithSummary("Change a channel with the version last read. Missing fields stay, clear names nullable fields to empty; ownerUserId admins only.")
            .WithDescription("400 request.invalid (also an unknown name in clear). 403 channel.edit_forbidden. 404 channel.not_found. "
                + "409 channel.version_conflict, channel.number_taken.")
            .Produces<ChannelView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        channels.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteChannel")
            .WithSummary("Delete a channel with its schedule, programs and logo; open sessions of it end.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapGet("/{id:guid}/schedule", GetScheduleAsync)
            .WithName("getChannelSchedule")
            .WithSummary("The editable schedule: blocks with entries and fillers, channel-wide fillers and the schedule version. Owner and admins only.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces<ScheduleView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPut("/{id:guid}/schedule", ReplaceScheduleAsync)
            .WithName("replaceChannelSchedule")
            .WithSummary("Replace the whole schedule with the version last read; programs are rebuilt from the end of the running one.")
            .WithDescription("400 schedule.invalid (with field paths). 403 channel.edit_forbidden, channel.source_forbidden. "
                + "404 channel.not_found. 409 channel.version_conflict.")
            .Produces<ScheduleView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        channels.MapPost("/{id:guid}/reset", ResetAsync)
            .WithName("resetChannel")
            .WithSummary("Set every source position back to the start and rebuild from now: 202 { jobId } (job channel-schedule).")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces<JobAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPut("/{id:guid}/logo", SetLogoAsync)
            .WithName("setChannelLogo")
            .WithSummary("Replace the logo with a PNG or WebP body of at most 1 MiB and 1024 px per side. Returns the new signed logo URL.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found. 413 logo.too_large. 415 logo.unsupported (not PNG or WebP by its header), "
                + "request.unsupported_media_type (Content-Type other than image/png or image/webp).")
            .Accepts<Stream>("image/png", "image/webp")
            .Produces<LogoResult>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
        channels.MapDelete("/{id:guid}/logo", DeleteLogoAsync)
            .WithName("deleteChannelLogo")
            .WithSummary("Remove the logo.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapGet("/{id:guid}/logo", GetLogoAsync)
            .WithName("getChannelLogo")
            .WithSummary("The logo image. Use logoUrl (v and st from a signed URL with a time window), no header. Cache-Control: private, max-age=31536000, immutable.")
            .WithDescription("404 channel.not_found (also an invalid or expired signature, or a channel the signer may not see).")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: "image/png", additionalContentTypes: ["image/webp"])
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapGet("/{id:guid}/now", NowAsync)
            .WithName("getChannelNow")
            .WithSummary("The program at the server time (or at, UTC), the offset into it in ms and the next program. Reads one materialized row.")
            .WithDescription("404 channel.not_found. 503 channel.schedule_pending (no program at that time yet, a channel-schedule job is enqueued).")
            .Produces<NowView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        channels.MapGet("/{id:guid}/audio-pins", ListAudioPinsAsync)
            .WithName("listChannelAudioPins")
            .WithSummary("The audio track pins of the channel, oldest first. A hidden or removed item is listed without title (hidden); matched = the pin "
                + "resolves on every playable version of the item. Owner and admins only.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces<ChannelAudioPinList>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapGet("/{id:guid}/audio-pins/{itemId:guid}", GetAudioTracksAsync)
            .WithName("getChannelAudioTracks")
            .WithSummary("The playable versions of a movie, episode or clip and the embedded audio tracks of mediaVersionId (default version when "
                + "omitted), with the track the pin resolves to (pinnedIndex) and the one the channel rule picks (ruleIndex). Owner and admins only.")
            .WithDescription("400 request.invalid (field mediaVersionId: not a playable version of the item). 403 channel.edit_forbidden. "
                + "404 channel.not_found, item.not_found (not visible to the caller, removed, not playable or without media).")
            .Produces<ChannelAudioTracks>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPut("/{id:guid}/audio-pins/{itemId:guid}", PutAudioPinAsync)
            .WithName("putChannelAudioPin")
            .WithSummary("Pin the audio track the channel plays for the item, by the stream index of an embedded audio track of mediaVersionId "
                + "(default version when omitted). Applies from one of the next programs; the running one keeps its audio.")
            .WithDescription("400 request.invalid (field streamIndex: missing body or no such audio track; field mediaVersionId). "
                + "403 channel.edit_forbidden. 404 channel.not_found, item.not_found. 409 channel.audio_pins_full (at most 1000 pins per channel).")
            .Produces<ChannelAudioTracks>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        channels.MapDelete("/{id:guid}/audio-pins/{itemId:guid}", DeleteAudioPinAsync)
            .WithName("deleteChannelAudioPin")
            .WithSummary("Remove the pin of the item; the channel rule applies again from one of the next programs. 204 also without a pin.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var editor = api.MapGroup("/livetv").WithTags(Tag)
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        editor.MapGet("/options", OptionsAsync)
            .WithName("getLiveTvOptions")
            .WithSummary("Live TV options for channel editors: configured profiles, the default time zone of new channels and whether the caller may create channels.")
            .Produces<LiveTvOptionsView>();
        editor.MapGet("/users", EditorUsersAsync)
            .WithName("listLiveTvEditorUsers")
            .WithSummary("Editor user directory: id and sign-in name of every active user a channel editor may choose as a member of a selected channel, by name.")
            .WithDescription("403 channel.edit_forbidden (not an admin, not allowed to create channels and owner of no channel).")
            .Produces<IReadOnlyList<LiveTvUserView>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }

    private const string LogoCacheControl = "private, max-age=31536000, immutable";

    private const string DirectoryCacheControl = "private, no-store";

    private static async Task<Results<Ok<IReadOnlyList<ChannelSummary>>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        HttpContext context, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? ImageEtag.Cached(context, await channels.ListAsync(viewer, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Created<ChannelView>, ProblemHttpResult>> CreateAsync(
        ChannelCreate request, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await channels.CreateAsync(viewer, request, cancellationToken);
        return result.Value is { } channel ? TypedResults.Created($"channels/{channel.Id}", channel) : Problem(result);
    }

    private static async Task<Results<Ok<ChannelView>, StatusCodeHttpResult, ProblemHttpResult>> GetAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? CachedOrProblem(context, await channels.GetAsync(viewer, id, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<ChannelView>, ProblemHttpResult>> UpdateAsync(
        Guid id, ChannelPatch request, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await channels.UpdateAsync(viewer, id, request, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await channels.DeleteAsync(viewer, id, cancellationToken);
        return result.Succeeded ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<ScheduleView>, ProblemHttpResult>> GetScheduleAsync(
        Guid id, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await channels.GetScheduleAsync(viewer, id, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<ScheduleView>, ProblemHttpResult>> ReplaceScheduleAsync(
        Guid id, ScheduleView request, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await channels.ReplaceScheduleAsync(viewer, id, request, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> ResetAsync(
        Guid id, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await channels.ResetAsync(viewer, id, cancellationToken);
        return result.Succeeded ? TypedResults.Accepted($"jobs/{result.Value}", new JobAccepted(result.Value)) : Problem(result);
    }

    private static async Task<Results<Ok<LogoResult>, ProblemHttpResult>> SetLogoAsync(
        Guid id, HttpRequest request, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await channels.SetLogoAsync(viewer, id, request.Body, request.ContentType, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteLogoAsync(
        Guid id, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await channels.DeleteLogoAsync(viewer, id, cancellationToken);
        return result.Succeeded ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> GetLogoAsync(
        Guid id, string? v, string? st, HttpContext context, ChannelLogoFiles logos, ILiveTvChannels channels, CancellationToken cancellationToken)
    {
        if (await logos.SignerAsync(st, id, v, cancellationToken) is not { } signer)
            return ApiProblem.Create(StatusCodes.Status404NotFound, LiveTvErrors.ChannelNotFound, "Channel not found.");
        var result = await channels.OpenLogoAsync(signer, id, v!, cancellationToken);
        if (result.Value is not { } logo)
            return Problem(result);
        context.Response.Headers.CacheControl = LogoCacheControl;
        return TypedResults.PhysicalFile(logo.Path, logo.ContentType);
    }

    private static async Task<Results<Ok<NowView>, ProblemHttpResult>> NowAsync(
        Guid id, DateTimeOffset? at, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await channels.NowAsync(viewer, id, at, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<ChannelAudioPinList>, ProblemHttpResult>> ListAudioPinsAsync(
        Guid id, ClaimsPrincipal user, ItemService items, IChannelAudioPins pins, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await pins.ListAsync(viewer, id, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<ChannelAudioTracks>, ProblemHttpResult>> GetAudioTracksAsync(
        Guid id, Guid itemId, Guid? mediaVersionId, ClaimsPrincipal user, ItemService items, IChannelAudioPins pins,
        CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await pins.TracksAsync(viewer, id, itemId, mediaVersionId, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<ChannelAudioTracks>, ProblemHttpResult>> PutAudioPinAsync(
        Guid id, Guid itemId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ChannelAudioPinInput? request, ClaimsPrincipal user,
        ItemService items, IChannelAudioPins pins, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await pins.PutAsync(viewer, id, itemId, request, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAudioPinAsync(
        Guid id, Guid itemId, ClaimsPrincipal user, ItemService items, IChannelAudioPins pins, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await pins.DeleteAsync(viewer, id, itemId, cancellationToken);
        return result.Succeeded ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<LiveTvOptionsView>, ProblemHttpResult>> OptionsAsync(
        ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken) =>
        await ViewerAsync(user, items, cancellationToken) is { } viewer
            ? TypedResults.Ok(await channels.OptionsAsync(viewer, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<IReadOnlyList<LiveTvUserView>>, ProblemHttpResult>> EditorUsersAsync(
        HttpContext context, ClaimsPrincipal user, ItemService items, ILiveTvChannels channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await channels.EditorUsersAsync(viewer, cancellationToken);
        if (!result.Succeeded)
            return Problem(result);
        context.Response.Headers.CacheControl = DirectoryCacheControl;
        return TypedResults.Ok(result.Value!);
    }

    private static Results<Ok<T>, ProblemHttpResult> OkOrProblem<T>(LiveTvResult<T> result) =>
        result.Succeeded ? TypedResults.Ok(result.Value!) : Problem(result);

    internal static Results<Ok<T>, StatusCodeHttpResult, ProblemHttpResult> CachedOrProblem<T>(HttpContext context, LiveTvResult<T> result) =>
        result.Succeeded ? ImageEtag.Cached(context, result.Value!) : Problem(result);

    /// <summary>
    /// The problem of a failed <see cref="LiveTvResult{T}"/>; a field path in the message goes to the extension <c>field</c>,
    /// the result's text and fields to <c>detail</c> and <c>errors</c> (D173).
    /// </summary>
    internal static ProblemHttpResult Problem<T>(LiveTvResult<T> result)
    {
        var (field, title) = LiveTvFields.Split(result.Message);
        var extensions = new Dictionary<string, object?>();
        if (field is not null)
            extensions["field"] = field;
        if (result.Text is { } text)
            return ApiProblem.Create(result.Status, result.Code ?? ProblemCodes.ForStatus(result.Status), title, text: text, fields: result.Fields, extensions: extensions);
        extensions[ProblemCodes.Extension] = result.Code;
        return TypedResults.Problem(statusCode: result.Status, title: title, extensions: extensions);
    }

    internal static async ValueTask<ItemViewer?> ViewerAsync(ClaimsPrincipal user, ItemService items, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;
}
