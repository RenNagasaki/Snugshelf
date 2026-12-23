using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.Items;
using Snugshelf.Core.Problems;
using Snugshelf.Data.Notifications;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Api;

/// <summary>Body of <c>PUT /users/me/notification-prefs</c>: the kinds to switch off, empty = all on.</summary>
public sealed record NotificationPrefsInput(IReadOnlyList<string?>? Off);

/// <summary>
/// The own notification box (D155): list, mark read, mark all read, delete, and the switches per kind. Every signed-in
/// user, guests and API keys included; the list follows the caller's item view like <c>GET /home</c>.
/// </summary>
public static class NotificationEndpoints
{
    public const string NotFoundCode = "notification.not_found";

    public static RouteGroupBuilder MapNotificationEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var notifications = api.MapGroup("/notifications").WithTags("Notifications").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        notifications.MapGet("/", ListAsync)
            .WithName("listNotifications")
            .WithSummary("The own notifications, newest first, with the unread count. before = nextBefore of the previous page, limit 1 to 100 (default 30). "
                + "An entry whose target item, library or Discover title the caller cannot see is neither listed nor counted; details per kind: "
                + "request-available quality (4k, standard); episode-on-shelf showId, season, episode, episodeTitle; episode-aired showId (local show only), season, episode, airDate; "
                + "feed-entry entryId, sourceTitle, thumbUrl (when set). "
                + "text is the line of the entry in the request language (addon kinds write it themselves). Entries of a kind not registered now (its addon disabled or missing) "
                + "are neither listed nor counted.")
            .WithDescription("400 request.invalid: before is not a cursor of this list, limit outside 1 to 100.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        notifications.MapPost("/{id:guid}/read", MarkReadAsync)
            .WithName("markNotificationRead")
            .WithSummary("Mark one own notification read. The event notification (change read) reaches the user's other clients.")
            .WithDescription("404 notification.not_found: unknown, foreign or deleted.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        notifications.MapPost("/read-all", MarkAllReadAsync)
            .WithName("markAllNotificationsRead")
            .WithSummary("Mark every own notification read (event notification, change read-all, when something changed).");
        notifications.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteNotification")
            .WithSummary("Delete one own notification. It stays deleted: the same event never creates it again (event notification, change deleted).")
            .WithDescription("404 notification.not_found: unknown, foreign or already deleted.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        var me = api.MapGroup("/users/me/notification-prefs").WithTags("Account").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        me.MapGet("", GetPrefsAsync)
            .WithName("getOwnNotificationPrefs")
            .WithSummary("The own notification switches: off = the kinds switched off, kinds = every kind registered now (core kinds, then addon kinds "
                + "<addonId>:<name>), switches = per kind its label in the request language and whether it is on.");
        me.MapPut("", SetPrefsAsync)
            .WithName("setOwnNotificationPrefs")
            .WithSummary("Replace the own notification switches with the kinds to switch off (empty = all on). A kind switched off creates no new notifications; "
                + "existing ones stay. Switches of kinds not registered now stay stored. The event notification-prefs carries the stored list to the user's other clients.")
            .WithDescription("400 request.invalid: missing body or list, a kind not registered now or a kind twice.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        return api;
    }

    private static async Task<Results<Ok<NotificationPage>, ProblemHttpResult>> ListAsync(
        ClaimsPrincipal user, ItemService items, NotificationService notifications, IRequestLanguage language, CancellationToken cancellationToken,
        string? before = null, int? limit = null)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var size = limit ?? NotificationService.DefaultLimit;
        if (size is < 1 or > NotificationService.MaxLimit)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, $"limit must be 1 to {NotificationService.MaxLimit}.",
                text: ProblemText.Of("problems.request.invalid.notifications_limit", ("max", NotificationService.MaxLimit)));
        return await notifications.ListAsync(viewer, await language.GetAsync(cancellationToken), before, size, cancellationToken) is { } page
            ? TypedResults.Ok(page)
            : ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "before is not a cursor of this list.",
                text: ProblemText.Of("problems.request.invalid.notifications_cursor"));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> MarkReadAsync(
        Guid id, ClaimsPrincipal user, NotificationService notifications, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return await notifications.MarkReadAsync(userId, id, cancellationToken) ? TypedResults.NoContent() : NotFound();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> MarkAllReadAsync(
        ClaimsPrincipal user, NotificationService notifications, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        await notifications.MarkAllReadAsync(userId, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, NotificationService notifications, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return await notifications.DeleteAsync(userId, id, cancellationToken) ? TypedResults.NoContent() : NotFound();
    }

    private static async Task<Results<Ok<NotificationPrefsView>, ProblemHttpResult>> GetPrefsAsync(
        ClaimsPrincipal user, NotificationService notifications, INotificationTexts texts, IRequestLanguage language, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return await notifications.GetPrefsAsync(userId, cancellationToken) is { } view
            ? TypedResults.Ok(WithSwitches(view, texts, await language.GetAsync(cancellationToken)))
            : ApiProblem.NotSignedIn();
    }

    private static async Task<Results<Ok<NotificationPrefsView>, ProblemHttpResult>> SetPrefsAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NotificationPrefsInput? request, ClaimsPrincipal user,
        NotificationService notifications, INotificationTexts texts, IRequestLanguage language, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        if (NotificationService.Validate(request?.Off, [.. await notifications.RegisteredKindsAsync(cancellationToken)]) is { } error)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, error.Code, error.Message, text: error.Text!, fields: [error.Field!]);
        return await notifications.SetPrefsAsync(userId, [.. request!.Off!.Select(k => k!)], cancellationToken) is { } view
            ? TypedResults.Ok(WithSwitches(view, texts, await language.GetAsync(cancellationToken)))
            : ApiProblem.NotSignedIn();
    }

    private static NotificationPrefsView WithSwitches(NotificationPrefsView view, INotificationTexts texts, string language) =>
        view with { Switches = [.. view.Kinds.Select(k => new NotificationKindSwitch(k, texts.Label(k, language), !view.Off.Contains(k)))] };

    private static async Task<ItemViewer?> ViewerAsync(ClaimsPrincipal user, ItemService items, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;

    private static ProblemHttpResult NotFound() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, NotFoundCode, "Notification not found.");
}
