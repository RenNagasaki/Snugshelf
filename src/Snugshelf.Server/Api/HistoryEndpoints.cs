using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.Progress;

namespace Snugshelf.Server.Api;

/// <summary>Ein Eintrag der eigenen Wiedergabe-Historie: das <c>PlayEvent</c> und die Karte seines Items.</summary>
public sealed record HistoryEntry(Guid EventId, DateTimeOffset PlayedAt, PlayOrigin Origin, ItemCard Item);

/// <summary>Eine Seite der Historie, neueste zuerst. <see cref="NextCursor"/> leer = letzte Seite. Keine Gesamtzahl.</summary>
public sealed record HistoryPage(IReadOnlyList<HistoryEntry> Items, string? NextCursor);

/// <summary>
/// <c>GET /users/me/history</c> (PLAYBACK „Fortschritt und Gesehen“, M3 Welle 0d H-6, Umsetzung <c>m3-progress</c>):
/// eigene <c>PlayEvent</c>s absteigend nach <c>PlayedAt</c>, dann Id (Index <c>PlayEvent (UserId, PlayedAt)</c>).
/// Parameter: <c>cursor</c> (undurchsichtig, aus <see cref="HistoryPage.NextCursor"/>), <c>limit</c> 1 bis
/// <see cref="MaxLimit"/> (Standard <see cref="DefaultLimit"/>), <c>origin</c> (Komma-Liste aus <c>session</c>, <c>import</c>,
/// <c>manual</c>, Standard <c>session,import</c>: „Serie gesehen“ schreibt bis zu 5.000 <c>Manual</c>-Events).
/// Sichtbarkeit per Join mit <c>VisibleItemsFor(viewer)</c> in der Abfrage, nicht nach dem Laden (sonst kurze Seiten).
/// Fehler: 400 <c>item.cursor_invalid</c> (derselbe Code wie bei <c>/items</c>, Text in <c>metadata.json</c>), 400
/// <c>request.invalid</c> (<see cref="ProblemCodes.BadRequest"/>) für ein unbekanntes <c>origin</c>. Lesen in
/// <c>Streaming/Progress/PlayHistory</c>, Karten über <see cref="ItemService.CardsAsync(Snugshelf.Core.Items.ItemViewer, IReadOnlyList{Guid}, CancellationToken)"/>.
/// </summary>
public static class HistoryEndpoints
{
    public const int DefaultLimit = 50;

    public const int MaxLimit = 100;

    public static RouteGroupBuilder MapHistoryEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/users/me/history", ListAsync)
            .WithTags("Users")
            .WithName("getMyHistory")
            .WithSummary("Own watch history (play events), newest first, cursor paging. origin = comma list of session|import|manual (default session,import).")
            .WithDescription("Only items the user may see. 400 item.cursor_invalid, request.invalid (unknown origin).")
            .RequireAuthorization()
            .Produces<HistoryPage>()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<Results<Ok<HistoryPage>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(HttpContext context, ClaimsPrincipal user,
        ItemService items, IPlayHistory history,
        string? cursor, int? limit, string? origin, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        if (PlayHistory.ParseOrigins(origin) is not { } origins)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "origin is a comma list of session, import, manual.",
                text: ProblemText.Of("problems.request.invalid.history_origin"));
        return await PageAsync(viewer, items, history, origins, cursor, Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit), cancellationToken) is { } page
            ? ImageEtag.Cached(context, page)
            : ApiProblem.Create(StatusCodes.Status400BadRequest, ItemService.CursorInvalidCode, "The cursor is not valid.");
    }

    /// <summary>One page as <c>getMyHistory</c> answers it (also for the <c>history</c> view), <c>null</c> for an invalid cursor.</summary>
    public static async Task<HistoryPage?> PageAsync(Snugshelf.Core.Items.ItemViewer viewer, ItemService items, IPlayHistory history,
        IReadOnlyCollection<PlayOrigin> origins, string? cursor, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(history);
        var page = await history.PageAsync(viewer, origins, cursor, limit, cancellationToken);
        if (page.Rows is not { } rows)
            return null;
        var cards = (await items.CardsAsync(viewer, [.. rows.Select(r => r.ItemId)], cancellationToken)).ToDictionary(c => c.Id);
        // Der Join in der Abfrage hat schon gefiltert, die Karten filtern noch einmal (z. B. gerade unsichtbar geworden).
        var entries = rows.Where(r => cards.ContainsKey(r.ItemId))
            .Select(r => new HistoryEntry(r.EventId, r.PlayedAt, r.Origin, cards[r.ItemId])).ToList();
        return new HistoryPage(entries, page.NextCursor);
    }
}
