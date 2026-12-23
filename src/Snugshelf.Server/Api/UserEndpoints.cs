using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Requests;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Users;

namespace Snugshelf.Server.Api;

/// <summary>Neue Einladung. <c>role</c> ist <c>admin</c> oder <c>user</c> (Standard).</summary>
public sealed record InviteRequest(string? Role, bool IsGuest, int? MaxAge, IReadOnlyList<Guid>? LibraryIds);

/// <summary>
/// Änderung eines Users durch einen Admin, fehlende Felder bleiben. <c>role</c>: <c>admin</c> oder <c>user</c>. <c>maxAge</c>
/// (0/6/12/16/18) setzt die Altersgrenze, <c>clearMaxAge: true</c> entfernt sie (beides zusammen → 400),
/// <c>unratedPolicy</c>: <c>show</c> oder <c>hide</c> (D66 Punkt 5).
/// Limits der Wiedergabe (D30, D39): <c>maxStreams</c>, <c>maxTranscodes</c>, <c>maxRemoteBitrate</c> (bit/s), 0 = unbegrenzt,
/// negativ → 400 (D81 M-7). <c>maxKeepMarks</c>: Kontingent der Behalten-Markierungen (M4, 0 = unbegrenzt).
/// <c>canCreateChannels</c>: may create Live TV channels while <c>liveTvCreators</c> is <c>adminsAndAllowed</c>.
/// Request rights (D146): <c>canRequest</c>, <c>canRequest4K</c>, <c>canRequestAdvanced</c>, <c>autoApprove</c>, <c>autoApprove4K</c>;
/// quotas <c>movieQuota</c>/<c>showQuota</c> as <c>{ limit, days }</c>, <c>clearMovieQuota</c>/<c>clearShowQuota</c> remove one.
/// Jede Änderung von Freigabe oder Limits schreibt <c>UserRestrictionsChanged</c>.
/// </summary>
public sealed record UserPatchRequest(
    string? Role = null,
    int? MaxAge = null,
    bool? ClearMaxAge = null,
    string? UnratedPolicy = null,
    int? MaxStreams = null,
    int? MaxTranscodes = null,
    long? MaxRemoteBitrate = null,
    int? MaxKeepMarks = null,
    bool? CanCreateChannels = null,
    bool? CanRequest = null,
    bool? CanRequest4K = null,
    bool? CanRequestAdvanced = null,
    bool? AutoApprove = null,
    bool? AutoApprove4K = null,
    RequestQuota? MovieQuota = null,
    bool? ClearMovieQuota = null,
    RequestQuota? ShowQuota = null,
    bool? ClearShowQuota = null);

/// <summary>
/// <c>PUT /users/me</c>: eigene Präferenzen der Wiedergabe (D81), fehlend = Standard. <c>themeMusic</c> (D125) schaltet die
/// Titelmusik für sich aus, fehlend = unverändert. <c>ambientBackdrop</c> (D151) likewise switches the app-wide backdrop.
/// </summary>
public sealed record OwnUserUpdateRequest(PlaybackPrefs? PlaybackPrefs, bool? ThemeMusic = null, bool? AmbientBackdrop = null);

/// <summary>Body of <c>PUT /users/me/sidebar-order</c> (D150).</summary>
public sealed record SidebarOrderInput(IReadOnlyList<string?>? Order);

/// <summary>The stored sidebar order, empty = default order.</summary>
public sealed record SidebarOrderView(IReadOnlyList<string> Order);

/// <summary>Body of <c>PUT /users/me/home-shelves</c>: the whole ordered list of home shelves.</summary>
public sealed record HomeShelvesInput(IReadOnlyList<HomeShelfInput?>? Shelves = null);

/// <summary>Body of <c>PUT /users/me/home-carousel</c> (D152): <c>mode</c> required, missing <c>libraryIds</c> = <c>[]</c>.</summary>
public sealed record HomeCarouselUpdate(string? Mode = null, IReadOnlyList<Guid>? LibraryIds = null);

/// <summary>Body of <c>PUT /users/me/language</c> (D162): <c>de</c>, <c>en</c>, or <c>null</c> or left out = server default.</summary>
public sealed record UserLanguageUpdate(string? Language = null);

/// <summary>Body of <c>PUT /users/me/theme-language</c> (D162): <c>ownLanguage</c> required.</summary>
public sealed record ThemeLanguageUpdate(bool? OwnLanguage = null);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>
/// User-Verwaltung (ARCHITECTURE §7 „Admin“, M0 T11) unter <c>/users</c>, nur Policy <c>admin</c>, und der eigene
/// Passwortwechsel <c>PUT /users/me/password</c>. Systemuser erscheinen nicht und sind für jede Änderung 404.
/// </summary>
public static class UserEndpoints
{
    public static RouteGroupBuilder MapUserEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        var me = api.MapGroup("/users/me").WithTags("Account");
        me.MapGet("", GetMeAsync)
            .WithName("getOwnUser")
            .WithSummary("The signed-in user. Only here: language (D162, de, en or null = server default) and effectiveLanguage, the UI language that applies.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("", UpdateMeAsync)
            .WithName("updateOwnUser")
            .WithSummary("Replace the own playback preferences (audio and subtitle language as ISO 639-2/B or BCP 47, subtitle mode, max quality). themeMusic (default true) plays theme music on detail pages, ambientBackdrop (default true) shows the app-wide backdrop following the home carousel; each left out = unchanged.")
            .WithDescription("400 request.invalid: unknown language, subtitle mode or quality.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/sidebar-order", SetSidebarOrderAsync)
            .WithName("setOwnSidebarOrder")
            .WithSummary("Replace the own sidebar order (D150): client-defined keys, at most 200, each 1 to 200 characters of a-z, 0-9 and ':._-' starting with a letter or digit, no duplicates. An empty list restores the default order. The event sidebar-order carries the stored order to the user's other clients; GET /users/me returns it as sidebarOrder.")
            .WithDescription("400 request.invalid: missing body or list, an invalid or duplicate key, more than 200 keys.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapGet("/home-shelves", GetHomeShelvesAsync)
            .WithName("getOwnHomeShelves")
            .WithSummary("The own home shelves (sections of the home page) in their order: the stored list including keys this server does not know "
                + "(clients ignore keys they do not know), then every known key missing from it in default order and switched on. Known keys in default "
                + "order: featured, continue-watching, recommendations, recently-added, surprise, next-up, watchlist, soon-deleted. stored is false while "
                + "the user never stored a list; shelves then is the default order, all on.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/home-shelves", SetHomeShelvesAsync)
            .WithName("setOwnHomeShelves")
            .WithSummary("Replace the own home shelves with an ordered list of { key, on }: at most 64 entries, each key 1 to 100 characters of a-z, "
                + "0-9, ':' and '-', no duplicates, on required. Unknown keys are stored and returned. Returns the shelves like getOwnHomeShelves; the "
                + "event home-shelves carries them to the user's other clients.")
            .WithDescription("400 request.invalid: missing body or list, more than 64 entries, a malformed or duplicate key, an entry without on.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/home-carousel", SetHomeCarouselAsync)
            .WithName("setOwnHomeCarousel")
            .WithSummary("Replace the own home carousel choice (D152): mode newest or random, libraryIds the libraries the random selection draws from "
                + "(duplicates count once, at most 50, each a library the caller sees, not deleting, no clips library; empty or missing = the server default "
                + "set). Returns the stored choice; the event home-carousel carries it to the user's other clients; GET /users/me returns it as homeCarousel.")
            .WithDescription("400 request.invalid: missing body or mode, a mode other than newest or random, more than 50 distinct libraries or a library "
                + "the caller cannot pick. A malformed library id gets the framework's 400 without code.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/language", SetLanguageAsync)
            .WithName("setOwnLanguage")
            .WithSummary("Set the own user language (D162): de, en, or null = the server default (the base of the server's metadata language when it is "
                + "a UI language, otherwise en). It drives the WebUI language. Returns the stored and the effective language; the event user-language "
                + "carries both to the user's other clients; GET /users/me returns them as language and effectiveLanguage.")
            .WithDescription("400 request.invalid: missing body or a language other than de, en or null.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/theme-language", SetThemeLanguageAsync)
            .WithName("setOwnThemeLanguage")
            .WithSummary("Set the own theme option (D162): ownLanguage true = prefer theme music in the own user language, false (default) = the "
                + "original language first. Item views then carry the themeUrl of the variant the option selects; the event theme-language tells the "
                + "user's other clients; GET /users/me returns it as themeOwnLanguage.")
            .WithDescription("400 request.invalid: missing body or ownLanguage.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapPut("/password", ChangePasswordAsync)
            .WithName("changeOwnPassword")
            .WithSummary("Change the own password. The answer carries a new token pair for this device, all other devices sign in again.")
            .WithDescription("403 auth.invalid_credentials: the current password is wrong. 403 auth.api_key_forbidden: called with an API key.")
            .RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        var users = api.MapGroup("/users").WithTags("Admin").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        users.MapGet("/", ListAsync)
            .WithName("listUsers")
            .WithSummary("All users without system users.")
            .Produces(StatusCodes.Status304NotModified);
        users.MapGet("/{id:guid}", GetAsync)
            .WithName("getUser")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);
        users.MapPost("/invite", InviteAsync)
            .WithName("inviteUser")
            .WithSummary("Create an invitation. The code is only in this answer (D42), the link carries it in the fragment (/#/invite?code=).")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        users.MapPost("/{id:guid}/reset-code", ResetCodeAsync)
            .WithName("createResetCode")
            .WithSummary("Create a password reset code (D42). The code is only in this answer, older codes of the user stop working.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        users.MapPost("/{id:guid}/disable", DisableAsync)
            .WithName("disableUser")
            .WithSummary("Disable a user: all sign-ins and event streams end.")
            .WithDescription("409 user.last_admin, 409 user.self_lockout (D38).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        users.MapPost("/{id:guid}/enable", EnableAsync)
            .WithName("enableUser")
            .WithSummary("Enable a disabled user. The user signs in again.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        users.MapPatch("/{id:guid}", PatchAsync)
            .WithName("updateUser")
            .WithSummary("Change role, age limit, playback limits and request rights. Demoting an admin ends their sign-ins (D43), promoting takes effect with the next refresh.")
            .WithDescription("maxAge (0, 6, 12, 16, 18) sets the age limit, clearMaxAge: true removes it, unratedPolicy (show, hide) decides about "
                + "items without age rating while a limit is set. Both are stored for admins but have no effect. maxStreams, maxTranscodes and "
                + "maxRemoteBitrate (bit/s) limit playback, maxKeepMarks the number of own keep marks, 0 means unlimited. "
                + "canCreateChannels lets the user create Live TV channels while the server setting liveTvCreators is adminsAndAllowed. Request rights (canRequest, canRequest4K, canRequestAdvanced, autoApprove, autoApprove4K) and quotas (movieQuota, showQuota as { limit 1..1000, days 1..365 }, clearMovieQuota, clearShowQuota; 400 user.quota_invalid, 400 user.guest_no_requests for a right on a guest). 400 request.invalid: maxAge together with clearMaxAge, "
                + "an invalid value or a negative limit. 409 user.last_admin (D38).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        users.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteUser")
            .WithSummary("Delete a user (D37). purgeHistory=true deletes the watch history instead of anonymizing it.")
            .WithDescription("409 user.last_admin, 409 user.self_lockout (D38).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Results<Ok<AuthTokens>, ProblemHttpResult>> ChangePasswordAsync(
        ChangePasswordRequest request, ClaimsPrincipal user, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId || SnugshelfClaims.DeviceId(user) is not { } deviceId)
            return ApiProblem.NotSignedIn();
        var result = await auth.ChangePasswordAsync(userId, deviceId, request.CurrentPassword, request.NewPassword,
            context.Connection.RemoteIpAddress, cancellationToken);
        return AuthEndpoints.ToResult(context, result);
    }

    private static async Task<Results<Ok<UserView>, StatusCodeHttpResult, ProblemHttpResult>> GetMeAsync(HttpContext context, ClaimsPrincipal user,
        UserAdminService users, ItemService items, CancellationToken cancellationToken) =>
        await OwnViewerAsync(user, items, cancellationToken) is { } viewer && await users.GetOwnAsync(viewer.UserId, viewer, cancellationToken) is { } view
            ? ImageEtag.Cached(context, view)
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<UserView>, ProblemHttpResult>> UpdateMeAsync(OwnUserUpdateRequest request, ClaimsPrincipal user,
        UserAdminService users, ItemService items, CancellationToken cancellationToken)
    {
        if (await OwnViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await users.UpdateOwnPrefsAsync(viewer.UserId, viewer, request.PlaybackPrefs, request.ThemeMusic, request.AmbientBackdrop, cancellationToken);
        return result.Value is { } view ? TypedResults.Ok(view) : Problem(result);
    }

    private static async Task<Results<Ok<HomeCarouselChoice>, ProblemHttpResult>> SetHomeCarouselAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] HomeCarouselUpdate? request, ClaimsPrincipal user,
        UserAdminService users, ItemService items, CancellationToken cancellationToken)
    {
        if (await OwnViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await users.SetOwnHomeCarouselAsync(viewer.UserId, viewer, request?.Mode, request?.LibraryIds, cancellationToken);
        return result.Value is { } choice ? TypedResults.Ok(choice) : Problem(result);
    }

    private static async Task<Results<Ok<UserLanguageView>, ProblemHttpResult>> SetLanguageAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] UserLanguageUpdate? request, ClaimsPrincipal user,
        UserAdminService users, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        if (request is null)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The body is missing.",
                text: ProblemText.Of("problems.request.invalid.users_body_missing"));
        var result = await users.SetOwnLanguageAsync(userId, request.Language, cancellationToken);
        return result.Value is { } view ? TypedResults.Ok(view) : Problem(result);
    }

    private static async Task<Results<Ok<ThemeLanguageView>, ProblemHttpResult>> SetThemeLanguageAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ThemeLanguageUpdate? request, ClaimsPrincipal user,
        UserAdminService users, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        if (request?.OwnLanguage is not { } ownLanguage)
        {
            var required = ProblemText.Of("problems.request.invalid.users_own_language_required");
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "ownLanguage is required.", text: required,
                fields: [new ProblemField("ownLanguage", required)]);
        }
        var result = await users.SetOwnThemeLanguageAsync(userId, ownLanguage, cancellationToken);
        return result.Value is { } view ? TypedResults.Ok(view) : Problem(result);
    }

    /// <summary>The caller's item view exactly like <c>GET /home</c>: an API key without admin rights sees what <c>/home</c> shows it.</summary>
    private static async Task<ItemViewer?> OwnViewerAsync(ClaimsPrincipal user, ItemService items, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;

    private static async Task<Results<Ok<HomeShelvesView>, StatusCodeHttpResult, ProblemHttpResult>> GetHomeShelvesAsync(HttpContext context,
        ClaimsPrincipal user, UserAdminService users, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId && await users.GetOwnHomeShelvesAsync(userId, cancellationToken) is { } view
            ? ImageEtag.Cached(context, view)
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<HomeShelvesView>, ProblemHttpResult>> SetHomeShelvesAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] HomeShelvesInput? request, ClaimsPrincipal user,
        UserAdminService users, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await users.SetOwnHomeShelvesAsync(userId, request?.Shelves, cancellationToken);
        return result.Value is { } view ? TypedResults.Ok(view) : Problem(result);
    }

    private static async Task<Results<Ok<SidebarOrderView>, ProblemHttpResult>> SetSidebarOrderAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SidebarOrderInput? request, ClaimsPrincipal user,
        UserAdminService users, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await users.SetOwnSidebarOrderAsync(userId, request?.Order, cancellationToken);
        return result.Value is { } order ? TypedResults.Ok(new SidebarOrderView(order)) : Problem(result);
    }

    private static async Task<Results<Ok<IReadOnlyList<UserView>>, StatusCodeHttpResult>> ListAsync(HttpContext context, UserAdminService users,
        CancellationToken cancellationToken) =>
        ImageEtag.OkOrNotModified(context, await users.ListAsync(cancellationToken));

    private static async Task<Results<Ok<UserView>, StatusCodeHttpResult, ProblemHttpResult>> GetAsync(Guid id, HttpContext context, UserAdminService users,
        CancellationToken cancellationToken) =>
        await users.GetAsync(id, cancellationToken) is { } view
            ? ImageEtag.Cached(context, view)
            : ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.UserNotFound, "User not found.");

    private static async Task<Results<Created<InvitationCreated>, ProblemHttpResult>> InviteAsync(
        InviteRequest request, ClaimsPrincipal user, HttpContext context, UserAdminService users, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        if (ParseRole(request.Role ?? SnugshelfClaims.UserRole) is not { } role)
            return InvalidRole();
        var result = await users.InviteAsync(actorId, role, request.IsGuest, request.MaxAge, request.LibraryIds, Ip(context), cancellationToken);
        NoStore(context);
        return result.Value is { } created ? TypedResults.Created((string?)null, created) : Problem(result);
    }

    private static async Task<Results<Created<ResetCodeCreated>, ProblemHttpResult>> ResetCodeAsync(
        Guid id, ClaimsPrincipal user, HttpContext context, UserAdminService users, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var result = await users.CreateResetCodeAsync(actorId, id, Ip(context), cancellationToken);
        NoStore(context);
        return result.Value is { } created ? TypedResults.Created((string?)null, created) : Problem(result);
    }

    private static Task<Results<Ok<UserView>, ProblemHttpResult>> DisableAsync(
        Guid id, ClaimsPrincipal user, HttpContext context, UserAdminService users, CancellationToken cancellationToken) =>
        RunAsync(user, actorId => users.DisableAsync(actorId, id, Ip(context), cancellationToken));

    private static Task<Results<Ok<UserView>, ProblemHttpResult>> EnableAsync(
        Guid id, ClaimsPrincipal user, HttpContext context, UserAdminService users, CancellationToken cancellationToken) =>
        RunAsync(user, actorId => users.EnableAsync(actorId, id, Ip(context), cancellationToken));

    private static async Task<Results<Ok<UserView>, ProblemHttpResult>> PatchAsync(
        Guid id, UserPatchRequest request, ClaimsPrincipal user, HttpContext context, UserAdminService users, CancellationToken cancellationToken)
    {
        if (request.Role is null && request.MaxAge is null && request.ClearMaxAge is not true && request.UnratedPolicy is null
            && request.MaxStreams is null && request.MaxTranscodes is null && request.MaxRemoteBitrate is null && request.MaxKeepMarks is null
            && request.CanCreateChannels is null && RequestRights(request) is null)
        {
            // Nichts zu ändern: den aktuellen Stand zurückgeben.
            return await users.GetAsync(id, cancellationToken) is { } view
                ? TypedResults.Ok(view)
                : ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.UserNotFound, "User not found.");
        }
        UserRole? role = null;
        if (request.Role is not null && (role = ParseRole(request.Role)) is null)
            return InvalidRole();
        UnratedPolicy? unrated = null;
        if (request.UnratedPolicy is not null && (unrated = ParsePolicy(request.UnratedPolicy)) is null)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "unratedPolicy must be 'show' or 'hide'.",
                text: ProblemText.Of("problems.request.invalid.users_unrated_policy"));
        var update = new UserUpdate(role, request.MaxAge, request.ClearMaxAge is true, unrated, request.MaxStreams, request.MaxTranscodes, request.MaxRemoteBitrate,
            request.MaxKeepMarks, request.CanCreateChannels, RequestRights(request));
        return await RunAsync(user, actorId => users.UpdateAsync(actorId, id, update, Ip(context), cancellationToken));
    }

    private static RequestRightsUpdate? RequestRights(UserPatchRequest request) =>
        request.CanRequest is null && request.CanRequest4K is null && request.CanRequestAdvanced is null && request.AutoApprove is null
            && request.AutoApprove4K is null && request.MovieQuota is null && request.ClearMovieQuota is not true && request.ShowQuota is null
            && request.ClearShowQuota is not true
            ? null
            : new RequestRightsUpdate(request.CanRequest, request.CanRequest4K, request.CanRequestAdvanced, request.AutoApprove, request.AutoApprove4K,
                request.MovieQuota, request.ClearMovieQuota is true, request.ShowQuota, request.ClearShowQuota is true);

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, HttpContext context, UserAdminService users, CancellationToken cancellationToken, bool purgeHistory = false)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var result = await users.DeleteAsync(actorId, id, purgeHistory, Ip(context), cancellationToken);
        return result.Code is null ? TypedResults.NoContent() : Problem(result);
    }

    private static async Task<Results<Ok<UserView>, ProblemHttpResult>> RunAsync(ClaimsPrincipal user, Func<Guid, Task<UserResult<UserView>>> action)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var result = await action(actorId);
        return result.Value is { } view ? TypedResults.Ok(view) : Problem(result);
    }

    private static UserRole? ParseRole(string role) => role switch
    {
        SnugshelfClaims.AdminRole => UserRole.Admin,
        SnugshelfClaims.UserRole => UserRole.User,
        _ => null,
    };

    private static UnratedPolicy? ParsePolicy(string policy) =>
        Enum.GetValues<UnratedPolicy>().Select(p => (UnratedPolicy?)p).FirstOrDefault(p => UserAdminService.PolicyName(p!.Value) == policy);

    private static string? Ip(HttpContext context) => context.Connection.RemoteIpAddress?.ToString();

    /// <summary>Antworten mit Code nie zwischenspeichern (Proxy, Browser).</summary>
    private static void NoStore(HttpContext context) => context.Response.Headers.CacheControl = "no-store";

    private static ProblemHttpResult Problem<T>(UserResult<T> result) => ApiProblem.From(result);

    private static ProblemHttpResult InvalidRole() => ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "role must be 'admin' or 'user'.",
        text: ProblemText.Of("problems.request.invalid.users_role"));
}
