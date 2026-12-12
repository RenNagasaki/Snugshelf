using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.Items;
using Snugshelf.Integrations.YouTube;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /youtube/settings</c>: the stored values without secrets, plus the redirect URI to register at Google.</summary>
public sealed record YouTubeSettingsResponse(string? ClientId, bool HasSecret, bool HasApiKey, string RedirectUri);

/// <summary>Body of <c>POST /youtube/libraries/{libraryId}/channels</c>: channel URLs, ids (<c>UC...</c>) or handles.</summary>
public sealed record YouTubeFollowInput(IReadOnlyList<string?>? Channels);

/// <summary>Answer of the follow call: one result per input, in input order.</summary>
public sealed record YouTubeFollowResponse(IReadOnlyList<YouTubeFollowResult> Results);

/// <summary><c>GET /youtube/oauth/start</c>: the Google sign-in URL the client opens.</summary>
public sealed record YouTubeOAuthStartResponse(string Url);

/// <summary>
/// The YouTube library (D155 (i)): optional Google OAuth client and Data API key (admins), per-user follows, feed,
/// watched state and position, and the one-time subscription import. Logic in <c>Snugshelf.Integrations.YouTube</c>.
/// </summary>
public static class YouTubeEndpoints
{
    public const string CallbackPath = "/youtube/oauth/callback";

    public static RouteGroupBuilder MapYouTubeEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var youtube = api.MapGroup("/youtube").WithTags("YouTube");

        var admin = youtube.MapGroup("/settings").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        admin.MapGet("", GetSettingsAsync)
            .WithName("getYouTubeSettings")
            .WithSummary("Google OAuth client id, whether a client secret and a YouTube Data API key are stored (never their values), and the redirect URI to register for the client "
                + "(scheme and host of this request plus Http:BaseUrl; Google accepts only https except for localhost).");
        admin.MapPut("", SetSettingsAsync)
            .WithName("setYouTubeSettings")
            .WithSummary("Store the OAuth client and the Data API key. Per field: missing or null keeps the stored value, an empty string removes it. Secret and key are write-only "
                + "and encrypted; GET /server-settings never returns them. With client id and secret users can import their subscriptions once; with the key they can follow by @handle.")
            .WithDescription("400 youtube.settings_invalid: whitespace or control characters, client id over 300 or secret/key over 500 characters.")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        var libraries = youtube.MapGroup("/libraries/{libraryId:guid}").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        libraries.MapGet("", GetLibraryAsync)
            .WithName("getYouTubeLibrary")
            .WithSummary("A YouTube library the caller can see: name, handlesSupported (a Data API key is stored) and importAvailable (an OAuth client is stored).")
            .WithDescription("404 library.not_found: unknown, not a YouTube library, being deleted or without access.");
        libraries.MapGet("/channels", ListChannelsAsync)
            .WithName("listYouTubeChannels")
            .WithSummary("The channels the caller follows in this library, by title. feedFailing: the last three feed fetches failed.");
        libraries.MapPost("/channels", FollowAsync)
            .WithName("followYouTubeChannels")
            .WithSummary("Follow 1 to 100 channels: https://www.youtube.com/channel/UC..., UC... or (only with the stored Data API key) @handle and https://www.youtube.com/@handle. "
                + "One result per input: channel, or code youtube.channel_invalid, youtube.handle_needs_key, youtube.channel_not_found, youtube.unreachable, "
                + "youtube.api_key_rejected or youtube.follow_limit (at most 2000 per library). Following again is no error. A channel new to the server is fetched once; "
                + "its current videos notify nobody.")
            .WithDescription("400 youtube.channel_invalid: no list or more than 100 entries. 404 library.not_found.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        libraries.MapDelete("/channels/{channelId}", UnfollowAsync)
            .WithName("unfollowYouTubeChannel")
            .WithSummary("Stop following a channel (by its UC... id) in this library; the caller's notifications of its videos in this library go too.")
            .WithDescription("404 youtube.not_following or library.not_found.");
        libraries.MapGet("/videos", ListVideosAsync)
            .WithName("listYouTubeVideos")
            .WithSummary("Videos of the followed channels (channel = one UC... id), newest first, with the caller's watched flag and position. before = nextBefore of the "
                + "previous page, limit 1 to 100 (default 30). Videos the feed has not listed for 30 days are deleted.")
            .WithDescription("400 youtube.cursor_invalid: before is not a cursor of this list or limit is out of range.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        libraries.MapGet("/videos/{videoId}", GetVideoAsync)
            .WithName("getYouTubeVideo")
            .WithSummary("One video of a followed channel with the caller's state.")
            .WithDescription("404 youtube.video_not_found: unknown, deleted or of a channel the caller does not follow here.");
        libraries.MapPut("/videos/{videoId}/state", SetVideoStateAsync)
            .WithName("setYouTubeVideoState")
            .WithSummary("Set watched (true = watched now, false = not watched) and/or the position in seconds (0 to 604800). Missing fields stay. "
                + "Clients mark watched at 90 % of the duration.")
            .WithDescription("400 youtube.state_invalid: neither field or the position out of range. 404 youtube.video_not_found.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        libraries.MapPost("/videos/{videoId}/unavailable", MarkUnavailableAsync)
            .WithName("markYouTubeVideoUnavailable")
            .WithSummary("Report that the embedded player says the video is removed or private (player error 100); the feed then lists it as unavailable.")
            .WithDescription("404 youtube.video_not_found.");

        var oauth = youtube.MapGroup("/oauth");
        oauth.MapGet("/start", StartOAuthAsync).RequireAuthorization()
            .WithName("startYouTubeOAuth")
            .WithSummary("Start the one-time subscription import: returns the Google sign-in URL (scope youtube.readonly, PKCE, state valid 10 minutes). "
                + "After the sign-in Google calls the callback, which redirects to /youtube/{libraryId}?import=<id> of the WebUI (or ?importError=<code>).")
            .WithDescription("404 library.not_found. 409 youtube.oauth_not_configured: no OAuth client stored.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        oauth.MapGet("/callback", CallbackAsync).AllowAnonymous()
            .WithName("youTubeOAuthCallback")
            .WithSummary("Redirect target of the Google sign-in (anonymous). Takes the state once, exchanges the code, reads the subscriptions, discards the token "
                + "and redirects (302) to the library page with a one-time import id valid 10 minutes; errors redirect with importError "
                + "(youtube.oauth_denied, youtube.oauth_failed, youtube.oauth_not_configured).")
            .WithDescription("400 youtube.oauth_state_invalid: unknown, used or expired state.")
            .Produces(StatusCodes.Status302Found)
            .ProducesProblem(StatusCodes.Status400BadRequest);
        oauth.MapGet("/import/{id}", TakeImport).RequireAuthorization()
            .WithName("takeYouTubeImport")
            .WithSummary("The subscription list of a finished sign-in, once and only for the user who started it. Follow the chosen channels with followYouTubeChannels.")
            .WithDescription("404 youtube.import_not_found: unknown, foreign, already taken or expired.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Ok<YouTubeSettingsResponse>> GetSettingsAsync(
        HttpContext context, YouTubeSettingsService settings, SettingsLoadResult loaded, CancellationToken cancellationToken)
    {
        var view = await settings.GetAsync(cancellationToken);
        return TypedResults.Ok(new YouTubeSettingsResponse(view.ClientId, view.HasSecret, view.HasApiKey, RedirectUri(context.Request, loaded.Settings?.Http.BaseUrl)));
    }

    private static async Task<Results<Ok<YouTubeSettingsResponse>, ProblemHttpResult>> SetSettingsAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeSettingsInput? input, HttpContext context, YouTubeSettingsService settings,
        SettingsLoadResult loaded, CancellationToken cancellationToken)
    {
        var result = await settings.SetAsync(input ?? new YouTubeSettingsInput(), cancellationToken);
        if (!result.IsOk)
            return Problem(result);
        var view = result.Value!;
        return TypedResults.Ok(new YouTubeSettingsResponse(view.ClientId, view.HasSecret, view.HasApiKey, RedirectUri(context.Request, loaded.Settings?.Http.BaseUrl)));
    }

    private static async Task<Results<Ok<YouTubeLibraryView>, ProblemHttpResult>> GetLibraryAsync(
        Guid libraryId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeChannelService channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await channels.LibraryAsync(viewer, libraryId, cancellationToken));
    }

    private static async Task<Results<Ok<IReadOnlyList<YouTubeChannelView>>, ProblemHttpResult>> ListChannelsAsync(
        Guid libraryId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeChannelService channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await channels.ListAsync(viewer, libraryId, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeFollowResponse>, ProblemHttpResult>> FollowAsync(
        Guid libraryId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeFollowInput? input, ClaimsPrincipal user,
        IItemVisibilityCache visibility, YouTubeChannelService channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await channels.FollowAsync(viewer, libraryId, input?.Channels, cancellationToken);
        return result.IsOk ? TypedResults.Ok(new YouTubeFollowResponse(result.Value!)) : Problem(result);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> UnfollowAsync(
        Guid libraryId, string channelId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeChannelService channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await channels.UnfollowAsync(viewer, libraryId, channelId, cancellationToken);
        return result.IsOk ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<YouTubeFeedPage>, ProblemHttpResult>> ListVideosAsync(
        Guid libraryId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeChannelService channels, CancellationToken cancellationToken,
        string? channel = null, string? before = null, int? limit = null)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await channels.FeedAsync(viewer, libraryId, channel, before, limit ?? YouTubeChannelService.DefaultLimit, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeVideoView>, ProblemHttpResult>> GetVideoAsync(
        Guid libraryId, string videoId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeChannelService channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await channels.VideoAsync(viewer, libraryId, videoId, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeVideoView>, ProblemHttpResult>> SetVideoStateAsync(
        Guid libraryId, string videoId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeVideoStateInput? input, ClaimsPrincipal user,
        IItemVisibilityCache visibility, YouTubeChannelService channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await channels.SetStateAsync(viewer, libraryId, videoId, input, cancellationToken));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> MarkUnavailableAsync(
        Guid libraryId, string videoId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeChannelService channels, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await channels.MarkUnavailableAsync(viewer, libraryId, videoId, cancellationToken);
        return result.IsOk ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<YouTubeOAuthStartResponse>, ProblemHttpResult>> StartOAuthAsync(
        Guid libraryId, HttpContext context, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeOAuthService oauth, SettingsLoadResult loaded,
        CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await oauth.StartAsync(viewer, libraryId, RedirectUri(context.Request, loaded.Settings?.Http.BaseUrl), cancellationToken);
        return result.IsOk ? TypedResults.Ok(new YouTubeOAuthStartResponse(result.Value!)) : Problem(result);
    }

    private static async Task<Results<RedirectHttpResult, ProblemHttpResult>> CallbackAsync(
        HttpContext context, YouTubeOAuthService oauth, SettingsLoadResult loaded, CancellationToken cancellationToken,
        string? state = null, string? code = null, string? error = null)
    {
        var outcome = await oauth.CallbackAsync(state, code, error, cancellationToken);
        if (outcome is null)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, YouTubeErrors.OAuthStateInvalid, "The sign-in is unknown, used or expired. Start the import again.");
        var basePath = BasePath(context.Request, loaded.Settings?.Http.BaseUrl);
        var query = outcome.ImportId is { } id ? "import=" + Uri.EscapeDataString(id) : "importError=" + Uri.EscapeDataString(outcome.ErrorCode!);
        return TypedResults.Redirect($"{basePath}/youtube/{outcome.LibraryId:D}?{query}");
    }

    private static Results<Ok<YouTubeImportView>, ProblemHttpResult> TakeImport(string id, ClaimsPrincipal user, YouTubeOAuthService oauth)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return oauth.Take(userId, id) is { } import
            ? TypedResults.Ok(import)
            : ApiProblem.Create(StatusCodes.Status404NotFound, YouTubeErrors.ImportNotFound, "The subscription list is unknown, taken or expired.");
    }

    /// <summary>
    /// Scheme and <c>Host</c> of the request, then <c>Http:BaseUrl</c> (a proxy may strip the prefix), else the request's
    /// path base, then the callback route.
    /// </summary>
    internal static string RedirectUri(HttpRequest request, string? baseUrl) =>
        request.Scheme + "://" + request.Host.ToUriComponent() + BasePath(request, baseUrl) + SnugshelfHost.ApiPrefix + CallbackPath;

    private static string BasePath(HttpRequest request, string? baseUrl) =>
        string.IsNullOrEmpty(baseUrl) ? request.PathBase.ToUriComponent() : baseUrl;

    private static async Task<ItemViewer?> ViewerAsync(ClaimsPrincipal user, IItemVisibilityCache visibility, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await visibility.GetViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;

    private static Results<Ok<T>, ProblemHttpResult> Answer<T>(YouTubeResult<T> result) =>
        result.IsOk ? TypedResults.Ok(result.Value!) : Problem(result);

    private static ProblemHttpResult Problem<T>(YouTubeResult<T> result) => ApiProblem.Create(result.Status, result.Code!, result.Message!);
}
