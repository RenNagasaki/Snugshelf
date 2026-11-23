using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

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
/// <c>request.bad_request</c> für ein unbekanntes <c>origin</c>. Welle 0d: 501.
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
            .WithDescription("Only items the user may see. 400 item.cursor_invalid, request.bad_request (unknown origin).")
            .RequireAuthorization()
            .Produces<HistoryPage>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static Results<Ok<HistoryPage>, ProblemHttpResult> ListAsync(ClaimsPrincipal user, string? cursor, int? limit, string? origin)
    {
        if (SnugshelfClaims.UserId(user) is null)
            return ApiProblem.NotSignedIn();
        _ = (cursor, limit, origin);
        return ApiProblem.NotImplemented();
    }
}
