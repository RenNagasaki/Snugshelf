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

/// <summary><c>GET /youtube/settings</c>: the stored client without its secret, plus the redirect URI to register at Google.</summary>
public sealed record YouTubeSettingsResponse(string? ClientId, bool HasSecret, string RedirectUri);

/// <summary>
/// The YouTube library per user (D155 (i), D164): the Google OAuth client (admins), the caller's account link, and the
/// caller's subscriptions, new videos, channel uploads, own playlists, watched state and next video, read live from
/// YouTube. Logic in <c>Snugshelf.Integrations.YouTube</c>.
/// </summary>
public static class YouTubeEndpoints
{
    public const string CallbackPath = "/youtube/oauth/callback";

    public const string AccountPage = "/account/youtube";

    private const string LinkErrors = "409 youtube.not_linked: no linked account. 409 youtube.needs_relink: the link has to be renewed (reason in getYouTubeAccount). "
        + "409 youtube.quota_exceeded: the server's daily Data API quota is used up (resets at midnight Pacific time). 502 youtube.unreachable: YouTube did not answer.";

    public static RouteGroupBuilder MapYouTubeEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var youtube = api.MapGroup("/youtube").WithTags("YouTube");

        var admin = youtube.MapGroup("/settings").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        admin.MapGet("", GetSettingsAsync)
            .WithName("getYouTubeSettings")
            .WithSummary("Google OAuth client id, whether a client secret is stored (never its value), and the redirect URI to register for the client "
                + "(scheme and host of this request plus Http:BaseUrl; Google accepts only https except for localhost).");
        admin.MapPut("", SetSettingsAsync)
            .WithName("setYouTubeSettings")
            .WithSummary("Store the OAuth client users link their YouTube account with. Per field: missing or null keeps the stored value, an empty string removes it. "
                + "The secret is write-only and encrypted. Changing the client id marks every link needs-relink (youtube.client_changed), removing it "
                + "(youtube.oauth_not_configured).")
            .WithDescription("400 youtube.settings_invalid: whitespace or control characters, client id over 300 or secret over 500 characters.")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        var account = youtube.MapGroup("/account").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        account.MapGet("", GetAccountAsync)
            .WithName("getYouTubeAccount")
            .WithSummary("The caller's YouTube account link: linkAvailable (an OAuth client is stored), state none, active or needs-relink, reason of needs-relink "
                + "(youtube.grant_revoked, youtube.client_invalid, youtube.client_unauthorized, youtube.token_unreadable, youtube.client_changed, "
                + "youtube.oauth_not_configured), the own channel title and when it was linked.");
        account.MapPost("/link", StartLinkAsync)
            .WithName("startYouTubeAccountLink")
            .WithSummary("Start linking (or relinking) the caller's YouTube account: returns the Google consent URL (scope youtube.readonly, offline access, PKCE, "
                + "state valid 10 minutes). Google then calls the callback, which redirects to /account/youtube of the WebUI (?linkError=<code> on failure).")
            .WithDescription("409 youtube.oauth_not_configured: no OAuth client stored.")
            .ProducesProblem(StatusCodes.Status409Conflict);
        account.MapDelete("", UnlinkAsync)
            .WithName("unlinkYouTubeAccount")
            .WithSummary("Remove the caller's link with its bells, seen videos, watched states and YouTube notifications, and revoke the token at Google "
                + "(a failed revoke still removes the link).")
            .WithDescription("404 youtube.not_linked. 409 youtube.busy: the link is being changed; try again.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        youtube.MapGet("/oauth/callback", CallbackAsync).AllowAnonymous()
            .WithName("youTubeOAuthCallback")
            .WithSummary("Redirect target of the Google consent (anonymous). Takes the state once, exchanges the code for a refresh token, stores the link and "
                + "redirects (302) to /account/youtube; failures redirect with linkError (youtube.oauth_state_invalid, youtube.oauth_denied, youtube.oauth_failed, "
                + "youtube.oauth_not_configured, youtube.busy).")
            .Produces(StatusCodes.Status302Found);

        var libraries = youtube.MapGroup("/libraries/{libraryId:guid}").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        libraries.MapGet("", GetLibraryAsync)
            .WithName("getYouTubeLibrary")
            .WithSummary("A YouTube library the caller can see: name, linkAvailable and the caller's link state, reason and channel title.")
            .WithDescription("404 library.not_found: unknown, not a YouTube library, being deleted or without access.");
        libraries.MapGet("/channels", ListSubscriptionsAsync)
            .WithName("listYouTubeSubscriptions")
            .WithSummary("The caller's YouTube subscriptions by title with bell (false = notifications of this channel muted in Snugshelf). truncated: the account has "
                + "more than 2,000 subscriptions; the rest is not shown.")
            .WithDescription(LinkErrors)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapPut("/channels/{channelId}/bell", SetBellAsync)
            .WithName("setYouTubeChannelBell")
            .WithSummary("Switch the notifications of one subscribed channel on or off (body { \"on\": bool }); YouTube itself is not changed.")
            .WithDescription("400 youtube.state_invalid: no body. 404 youtube.not_subscribed: the linked account does not subscribe to the channel. " + LinkErrors)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/channels/{channelId}/videos", ListChannelUploadsAsync)
            .WithName("listYouTubeChannelUploads")
            .WithSummary("One page (up to 50) of a subscribed channel's uploads, newest first, with the caller's state. page = nextPage of the previous answer.")
            .WithDescription("404 youtube.not_subscribed. " + LinkErrors)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/videos", ListVideosAsync)
            .WithName("listYouTubeVideos")
            .WithSummary("New videos of all subscriptions from the channels' feeds (about the last 15 per channel), newest first, with the caller's watched flag and "
                + "position. before = nextBefore of the previous page, limit 1 to 100 (default 30). partial: some feeds are not read yet; ask again.")
            .WithDescription("400 youtube.cursor_invalid: before is not a cursor of this list or limit is out of range. " + LinkErrors)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/playlists", ListPlaylistsAsync)
            .WithName("listYouTubePlaylists")
            .WithSummary("The caller's own YouTube playlists. truncated: more than 500.")
            .WithDescription(LinkErrors)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/playlists/{playlistId}", GetPlaylistAsync)
            .WithName("getYouTubePlaylist")
            .WithSummary("An own playlist with its playable entries in order (private and deleted entries skipped, position counts the kept ones) and the caller's state. "
                + "truncated: more than 1,000 entries.")
            .WithDescription("404 youtube.playlist_not_found: not a playlist of the linked account. " + LinkErrors)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/videos/{videoId}", GetVideoAsync)
            .WithName("getYouTubeVideo")
            .WithSummary("One video of a subscribed channel, or with from=playlist:<id> an entry of that own playlist (position picks the entry when the video is in "
                + "it twice), with the caller's state.")
            .WithDescription("400 youtube.source_invalid: from is not feed, channel:<id> or playlist:<id>. 404 youtube.video_not_found: unknown, removed or not "
                + "reachable for the caller. " + LinkErrors)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/videos/{videoId}/next", GetNextVideoAsync)
            .WithName("getNextYouTubeVideo")
            .WithSummary("The video to play after this one: from=feed or channel:<id> the next older one not watched, from=playlist:<id> the next position "
                + "(position = the current entry's). 204: end of the list or the video is not in it.")
            .WithDescription("400 youtube.source_invalid. 404 youtube.source_not_found: the channel is not subscribed or the playlist not own. " + LinkErrors)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapPut("/videos/{videoId}/state", SetVideoStateAsync)
            .WithName("setYouTubeVideoState")
            .WithSummary("Set watched (true = watched now, false = not watched) and/or the position in seconds (0 to 604800). Missing fields stay. "
                + "Clients mark watched at 90 % of the duration.")
            .WithDescription("400 youtube.state_invalid: neither field or the position out of range. 404 youtube.video_not_found: not a video id. "
                + "409 youtube.not_linked.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Ok<YouTubeSettingsResponse>> GetSettingsAsync(
        HttpContext context, YouTubeSettingsService settings, SettingsLoadResult loaded, CancellationToken cancellationToken)
    {
        var view = await settings.GetAsync(cancellationToken);
        return TypedResults.Ok(new YouTubeSettingsResponse(view.ClientId, view.HasSecret, RedirectUri(context.Request, loaded.Settings?.Http.BaseUrl)));
    }

    private static async Task<Results<Ok<YouTubeSettingsResponse>, ProblemHttpResult>> SetSettingsAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeSettingsInput? input, HttpContext context, YouTubeSettingsService settings,
        SettingsLoadResult loaded, CancellationToken cancellationToken)
    {
        var result = await settings.SetAsync(input ?? new YouTubeSettingsInput(), cancellationToken);
        if (!result.IsOk)
            return Problem(result);
        var view = result.Value!;
        return TypedResults.Ok(new YouTubeSettingsResponse(view.ClientId, view.HasSecret, RedirectUri(context.Request, loaded.Settings?.Http.BaseUrl)));
    }

    private static async Task<Results<Ok<YouTubeAccountView>, ProblemHttpResult>> GetAccountAsync(
        ClaimsPrincipal user, YouTubeAccountService accounts, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return TypedResults.Ok(await accounts.GetAsync(userId, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeLinkStart>, ProblemHttpResult>> StartLinkAsync(
        HttpContext context, ClaimsPrincipal user, YouTubeAccountService accounts, SettingsLoadResult loaded, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return Answer(await accounts.StartAsync(userId, RedirectUri(context.Request, loaded.Settings?.Http.BaseUrl), cancellationToken));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> UnlinkAsync(
        HttpContext context, ClaimsPrincipal user, YouTubeAccountService accounts, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await accounts.UnlinkAsync(userId, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return result.IsOk ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<RedirectHttpResult> CallbackAsync(
        HttpContext context, YouTubeAccountService accounts, SettingsLoadResult loaded, CancellationToken cancellationToken,
        string? state = null, string? code = null, string? error = null)
    {
        var outcome = await accounts.CallbackAsync(state, code, error, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        var target = BasePath(context.Request, loaded.Settings?.Http.BaseUrl) + AccountPage;
        var failure = outcome is null ? YouTubeErrors.OAuthStateInvalid : outcome.ErrorCode;
        return TypedResults.Redirect(failure is null ? target : $"{target}?linkError={Uri.EscapeDataString(failure)}");
    }

    private static async Task<Results<Ok<YouTubeLibraryView>, ProblemHttpResult>> GetLibraryAsync(
        Guid libraryId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.LibraryAsync(viewer, libraryId, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeSubscriptionPage>, ProblemHttpResult>> ListSubscriptionsAsync(
        Guid libraryId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.SubscriptionsAsync(viewer, libraryId, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeSubscriptionView>, ProblemHttpResult>> SetBellAsync(
        Guid libraryId, string channelId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeBellInput? input, ClaimsPrincipal user,
        IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.SetBellAsync(viewer, libraryId, channelId, input, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeChannelUploads>, ProblemHttpResult>> ListChannelUploadsAsync(
        Guid libraryId, string channelId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken,
        string? page = null)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.UploadsAsync(viewer, libraryId, channelId, page, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeFeedPage>, ProblemHttpResult>> ListVideosAsync(
        Guid libraryId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken,
        string? before = null, int? limit = null)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.FeedAsync(viewer, libraryId, before, limit ?? YouTubeLibraryService.DefaultLimit, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubePlaylistSummaryPage>, ProblemHttpResult>> ListPlaylistsAsync(
        Guid libraryId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.PlaylistsAsync(viewer, libraryId, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubePlaylistDetail>, ProblemHttpResult>> GetPlaylistAsync(
        Guid libraryId, string playlistId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.PlaylistAsync(viewer, libraryId, playlistId, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeVideoView>, ProblemHttpResult>> GetVideoAsync(
        Guid libraryId, string videoId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken,
        string? from = null, int? position = null)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.VideoAsync(viewer, libraryId, videoId, from, position, cancellationToken));
    }

    private static async Task<Results<Ok<YouTubeVideoView>, NoContent, ProblemHttpResult>> GetNextVideoAsync(
        Guid libraryId, string videoId, ClaimsPrincipal user, IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken,
        string? from = null, int? position = null)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await library.NextAsync(viewer, libraryId, videoId, from, position, cancellationToken);
        if (!result.IsOk)
            return Problem(result);
        return result.Value is { } next ? TypedResults.Ok(next) : TypedResults.NoContent();
    }

    private static async Task<Results<Ok<YouTubeVideoStateView>, ProblemHttpResult>> SetVideoStateAsync(
        Guid libraryId, string videoId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeVideoStateInput? input, ClaimsPrincipal user,
        IItemVisibilityCache visibility, YouTubeLibraryService library, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, visibility, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await library.SetStateAsync(viewer, libraryId, videoId, input, cancellationToken));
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
