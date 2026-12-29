using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Routes.Other;

namespace Snugshelf.Server.Api.YouTube;

/// <summary>
/// The rows an earlier image stored for YouTube outside the addon store. They stay only while the addon still holds the
/// link they belong to; the rest goes.
/// </summary>
public interface IYouTubeOldRowsCheck
{
    Task CheckUserAsync(Guid userId, CancellationToken cancellationToken);

    Task CheckAllAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The operations below <c>/youtube</c> (D164), answered by the addon <c>snugshelf.youtube</c>. Without it the OAuth callback
/// sends the browser to the account page with an error, every other operation answers 404 <c>addon.not_found</c>.
/// </summary>
public sealed partial class YouTubeLegacyEndpoints(IYouTubeOldRowsCheck oldRows, ILogger<YouTubeLegacyEndpoints> logger) : ILegacyEndpoints
{
    private const string GetYouTubeSettings = "getYouTubeSettings";
    private const string SetYouTubeSettings = "setYouTubeSettings";
    private const string GetYouTubeAccount = "getYouTubeAccount";
    private const string StartYouTubeAccountLink = "startYouTubeAccountLink";
    private const string UnlinkYouTubeAccount = "unlinkYouTubeAccount";
    private const string YouTubeOAuthCallback = "youTubeOAuthCallback";
    private const string GetYouTubeLibrary = "getYouTubeLibrary";
    private const string ListYouTubeSubscriptions = "listYouTubeSubscriptions";
    private const string SetYouTubeChannelBell = "setYouTubeChannelBell";
    private const string ListYouTubeChannelUploads = "listYouTubeChannelUploads";
    private const string ListYouTubeVideos = "listYouTubeVideos";
    private const string ListYouTubePlaylists = "listYouTubePlaylists";
    private const string GetYouTubePlaylist = "getYouTubePlaylist";
    private const string GetYouTubeVideo = "getYouTubeVideo";
    private const string GetNextYouTubeVideo = "getNextYouTubeVideo";
    private const string SetYouTubeVideoState = "setYouTubeVideoState";

    private const string LinkFailedPage = WebUiPages.YouTubeAccount + "?linkError=" + YouTubeProblemCodes.OAuthFailed;

    private const string LinkErrors = "409 youtube.not_linked: no linked account. 409 youtube.needs_relink: the link has to be renewed (reason in getYouTubeAccount). "
        + "409 youtube.quota_exceeded: the server's daily Data API quota is used up (resets at midnight Pacific time). 502 youtube.unreachable: YouTube did not answer.";

    public string AddonId => "snugshelf.youtube";

    public IReadOnlyList<LegacyOperation> Operations { get; } =
    [
        new(GetYouTubeSettings),
        new(SetYouTubeSettings),
        new(GetYouTubeAccount),
        new(StartYouTubeAccountLink),
        new(UnlinkYouTubeAccount),
        new(YouTubeOAuthCallback, _ => AddonResult.Redirect(LinkFailedPage)),
        new(GetYouTubeLibrary),
        new(ListYouTubeSubscriptions),
        new(SetYouTubeChannelBell),
        new(ListYouTubeChannelUploads),
        new(ListYouTubeVideos),
        new(ListYouTubePlaylists),
        new(GetYouTubePlaylist),
        new(GetYouTubeVideo),
        new(GetNextYouTubeVideo),
        new(SetYouTubeVideoState),
    ];

    public void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var youtube = api.MapGroup("/youtube").WithTags("YouTube");

        var admin = youtube.MapGroup("/settings").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        admin.MapGet("", GetSettingsAsync)
            .WithName(GetYouTubeSettings)
            .WithSummary("Google OAuth client id, whether a client secret is stored (never its value), and the redirect URI to register for the client "
                + "(scheme and host of this request plus Http:BaseUrl; Google accepts only https except for localhost).")
            .Produces<YouTubeSettingsResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        admin.MapPut("", SetSettingsAsync)
            .WithName(SetYouTubeSettings)
            .WithSummary("Store the OAuth client users link their YouTube account with. Per field: missing or null keeps the stored value, an empty string removes it. "
                + "The secret is write-only and encrypted. Changing the client id marks every link needs-relink (youtube.client_changed), removing it "
                + "(youtube.oauth_not_configured).")
            .WithDescription("400 youtube.settings_invalid: whitespace or control characters, client id over 300 or secret over 500 characters.")
            .Produces<YouTubeSettingsResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var account = youtube.MapGroup("/account").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        account.MapGet("", GetAccountAsync)
            .WithName(GetYouTubeAccount)
            .WithSummary("The caller's YouTube account link: linkAvailable (an OAuth client is stored), state none, active or needs-relink, reason of needs-relink "
                + "(youtube.grant_revoked, youtube.client_invalid, youtube.client_unauthorized, youtube.token_unreadable, youtube.client_changed, "
                + "youtube.oauth_not_configured), the own channel title and when it was linked.")
            .Produces<YouTubeAccountView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        account.MapPost("/link", StartLinkAsync)
            .WithName(StartYouTubeAccountLink)
            .WithSummary("Start linking (or relinking) the caller's YouTube account: returns the Google consent URL (scope youtube.readonly, offline access, PKCE, "
                + "state valid 10 minutes). Google then calls the callback, which redirects to /account/youtube of the WebUI (?linkError=<code> on failure).")
            .WithDescription("409 youtube.oauth_not_configured: no OAuth client stored.")
            .Produces<YouTubeLinkStart>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status404NotFound);
        account.MapDelete("", UnlinkAsync)
            .WithName(UnlinkYouTubeAccount)
            .WithSummary("Remove the caller's link with its bells, seen videos, watched states and YouTube notifications, and revoke the token at Google "
                + "(a failed revoke still removes the link).")
            .WithDescription("404 youtube.not_linked. 409 youtube.busy: the link is being changed; try again.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        youtube.MapGet("/oauth/callback", CallbackAsync).AllowAnonymous()
            .WithName(YouTubeOAuthCallback)
            .WithSummary("Redirect target of the Google consent (anonymous). Takes the state once, exchanges the code for a refresh token, stores the link and "
                + "redirects (302) to /account/youtube; failures redirect with linkError (youtube.oauth_state_invalid, youtube.oauth_denied, youtube.oauth_failed, "
                + "youtube.oauth_not_configured, youtube.busy).")
            .Produces(StatusCodes.Status302Found);

        var libraries = youtube.MapGroup("/libraries/{libraryId:guid}").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        libraries.MapGet("", GetLibraryAsync)
            .WithName(GetYouTubeLibrary)
            .WithSummary("A YouTube library the caller can see: name, linkAvailable and the caller's link state, reason and channel title.")
            .WithDescription("404 library.not_found: unknown, not a YouTube library, being deleted or without access.")
            .Produces<YouTubeLibraryView>();
        libraries.MapGet("/channels", ListSubscriptionsAsync)
            .WithName(ListYouTubeSubscriptions)
            .WithEnrichedModel(nameof(YouTubeSubscriptionPage))
            .WithSummary("The caller's YouTube subscriptions by title with bell (false = notifications of this channel muted in Snugshelf). truncated: the account has "
                + "more than 2,000 subscriptions; the rest is not shown.")
            .WithDescription(LinkErrors)
            .Produces<YouTubeSubscriptionPage>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapPut("/channels/{channelId}/bell", SetBellAsync)
            .WithName(SetYouTubeChannelBell)
            .WithEnrichedModel(nameof(YouTubeSubscriptionView))
            .WithSummary("Switch the notifications of one subscribed channel on or off (body { \"on\": bool }); YouTube itself is not changed.")
            .WithDescription("400 youtube.state_invalid: no body. 404 youtube.not_subscribed: the linked account does not subscribe to the channel. " + LinkErrors)
            .Produces<YouTubeSubscriptionView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/channels/{channelId}/videos", ListChannelUploadsAsync)
            .WithName(ListYouTubeChannelUploads)
            .WithEnrichedModel(nameof(YouTubeChannelUploads))
            .WithSummary("One page (up to 50) of a subscribed channel's uploads, newest first, with the caller's state. page = nextPage of the previous answer.")
            .WithDescription("404 youtube.not_subscribed. " + LinkErrors)
            .Produces<YouTubeChannelUploads>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/videos", ListVideosAsync)
            .WithName(ListYouTubeVideos)
            .WithEnrichedModel(nameof(YouTubeFeedPage))
            .WithSummary("New videos of all subscriptions from the channels' feeds (about the last 15 per channel), newest first, with the caller's watched flag and "
                + "position. before = nextBefore of the previous page, limit 1 to 100 (default 30). partial: some feeds are not read yet; ask again.")
            .WithDescription("400 youtube.cursor_invalid: before is not a cursor of this list or limit is out of range. " + LinkErrors)
            .Produces<YouTubeFeedPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/playlists", ListPlaylistsAsync)
            .WithName(ListYouTubePlaylists)
            .WithEnrichedModel(nameof(YouTubePlaylistSummaryPage))
            .WithSummary("The caller's own YouTube playlists. truncated: more than 500.")
            .WithDescription(LinkErrors)
            .Produces<YouTubePlaylistSummaryPage>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/playlists/{playlistId}", GetPlaylistAsync)
            .WithName(GetYouTubePlaylist)
            .WithEnrichedModel(nameof(YouTubePlaylistDetail))
            .WithSummary("An own playlist with its playable entries in order (private and deleted entries skipped, position counts the kept ones) and the caller's state. "
                + "truncated: more than 1,000 entries.")
            .WithDescription("404 youtube.playlist_not_found: not a playlist of the linked account. " + LinkErrors)
            .Produces<YouTubePlaylistDetail>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/videos/{videoId}", GetVideoAsync)
            .WithName(GetYouTubeVideo)
            .WithEnrichedModel(nameof(YouTubeVideoView))
            .WithSummary("One video of a subscribed channel, or with from=playlist:<id> an entry of that own playlist (position picks the entry when the video is in "
                + "it twice), with the caller's state.")
            .WithDescription("400 youtube.source_invalid: from is not feed, channel:<id> or playlist:<id>. 404 youtube.video_not_found: unknown, removed or not "
                + "reachable for the caller. " + LinkErrors)
            .Produces<YouTubeVideoView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapGet("/videos/{videoId}/next", GetNextVideoAsync)
            .WithName(GetNextYouTubeVideo)
            .WithEnrichedModel(nameof(YouTubeVideoView))
            .WithSummary("The video to play after this one: from=feed or channel:<id> the next older one not watched, from=playlist:<id> the next position "
                + "(position = the current entry's). 204: end of the list or the video is not in it.")
            .WithDescription("400 youtube.source_invalid. 404 youtube.source_not_found: the channel is not subscribed or the playlist not own. " + LinkErrors)
            .Produces<YouTubeVideoView>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        libraries.MapPut("/videos/{videoId}/state", SetVideoStateAsync)
            .WithName(SetYouTubeVideoState)
            .WithSummary("Set watched (true = watched now, false = not watched) and/or the position in seconds (0 to 604800). Missing fields stay. "
                + "Clients mark watched at 90 % of the duration.")
            .WithDescription("400 youtube.state_invalid: neither field or the position out of range. 404 youtube.video_not_found: not a video id. "
                + "409 youtube.not_linked.")
            .Produces<YouTubeVideoStateView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static Task<IResult> GetSettingsAsync(HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, GetYouTubeSettings);

    private static Task<IResult> SetSettingsAsync([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeSettingsInput? input,
        HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, SetYouTubeSettings, input);

    private static Task<IResult> GetAccountAsync(HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, GetYouTubeAccount);

    private static Task<IResult> StartLinkAsync(HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, StartYouTubeAccountLink);

    private async Task<IResult> UnlinkAsync(HttpContext context, ILegacyDispatcher addon)
    {
        var answer = await addon.DispatchAsync(context, UnlinkYouTubeAccount);
        if (SnugshelfClaims.UserId(context.User) is { } userId)
            await CheckOldRowsAsync(stop => oldRows.CheckUserAsync(userId, stop));
        return answer;
    }

    private async Task<IResult> CallbackAsync(HttpContext context, ILegacyDispatcher addon, string? state = null, string? code = null, string? error = null)
    {
        var answer = await addon.DispatchAsync(context, YouTubeOAuthCallback);
        // The callback is anonymous and only the addon knows whose state it was.
        await CheckOldRowsAsync(oldRows.CheckAllAsync);
        return answer;
    }

    private static Task<IResult> GetLibraryAsync(Guid libraryId, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, GetYouTubeLibrary);

    private static Task<IResult> ListSubscriptionsAsync(Guid libraryId, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, ListYouTubeSubscriptions);

    private static Task<IResult> SetBellAsync(Guid libraryId, string channelId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeBellInput? input, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, SetYouTubeChannelBell, input);

    private static Task<IResult> ListChannelUploadsAsync(Guid libraryId, string channelId, HttpContext context, ILegacyDispatcher addon, string? page = null) =>
        addon.DispatchAsync(context, ListYouTubeChannelUploads);

    private static Task<IResult> ListVideosAsync(Guid libraryId, HttpContext context, ILegacyDispatcher addon, string? before = null, int? limit = null) =>
        addon.DispatchAsync(context, ListYouTubeVideos);

    private static Task<IResult> ListPlaylistsAsync(Guid libraryId, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, ListYouTubePlaylists);

    private static Task<IResult> GetPlaylistAsync(Guid libraryId, string playlistId, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, GetYouTubePlaylist);

    private static Task<IResult> GetVideoAsync(Guid libraryId, string videoId, HttpContext context, ILegacyDispatcher addon,
        string? from = null, int? position = null) =>
        addon.DispatchAsync(context, GetYouTubeVideo);

    private static Task<IResult> GetNextVideoAsync(Guid libraryId, string videoId, HttpContext context, ILegacyDispatcher addon,
        string? from = null, int? position = null) =>
        addon.DispatchAsync(context, GetNextYouTubeVideo);

    private static Task<IResult> SetVideoStateAsync(Guid libraryId, string videoId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeVideoStateInput? input, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, SetYouTubeVideoState, input);

    // Not the token of the request: the rows have to go even when the browser is already gone.
    private async Task CheckOldRowsAsync(Func<CancellationToken, Task> check)
    {
        try
        {
            await check(CancellationToken.None);
        }
#pragma warning disable CA1031 // The addon has answered already; the nightly check catches up.
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogCheckFailed(e);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking the old YouTube rows failed; the nightly check repeats it")]
    private partial void LogCheckFailed(Exception exception);
}
