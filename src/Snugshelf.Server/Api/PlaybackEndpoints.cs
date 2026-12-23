using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.Playback;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>POST /playback/decide</c> (PLAYBACK, D81): Route zu <see cref="DecideFlow"/>, der Ablauf liegt dort. Dazu die Sprachliste
/// und die Spurwahl je Serie (<c>/items/{id}/playback-prefs</c>, D83, Sicht des Aufrufers wie bei <c>/items</c>).
/// </summary>
public static class PlaybackEndpoints
{
    public static RouteGroupBuilder MapPlaybackEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/playback/decide", DecideAsync)
            .WithTags("Playback")
            .WithName("decidePlayback")
            .WithSummary("Decide direct play, remux or transcode, start or change the session and return signed stream and subtitle URLs.")
            .WithDescription("With sessionId the session keeps its ID and token and gets a new decision (track or quality change, fresh URLs). "
                + "Tracks the request does not name (audio, subtitle, subtitleOff) are kept from the session given by sessionId while "
                + "they belong to the chosen version; kept tracks are never written as series preferences. "
                + "With sessionId and fallback=decodeError the session continues as a forced transcode of its version from positionTicks "
                + "(reason client_decode_error); later decides with sessionId for that version stay transcode. "
                + "400 playback.profile_invalid, playback.stream_not_found, playback.fallback_invalid. 404 item.not_found, playback.version_not_found. "
                + "409 playback.not_playable, playback.parts_unavailable, playback.parts_incompatible, playback.session_not_replaceable, playback.session_conflict. 429 playback.limit_reached, playback.transcode_space.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.MapGet("/playback/languages", () => TypedResults.Ok<IReadOnlyList<PlaybackLanguageView>>(
                [.. PlaybackLanguages.Known.Select(l => new PlaybackLanguageView(l.Code, l.Bcp47))]))
            .WithTags("Playback")
            .WithName("listPlaybackLanguages")
            .WithSummary("Languages for audio and subtitle preferences: stored code (ISO 639-2/B) and BCP 47 for display names.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        api.MapGet("/items/{id:guid}/playback-prefs", GetShowPrefsAsync)
            .WithTags("Playback")
            .WithName("getShowPlaybackPrefs")
            .WithSummary("Track preferences of the signed-in user for a show: audio language, subtitle mode and subtitle language. Null fields fall back to the user's playbackPrefs.")
            .WithDescription("400 request.invalid (not a show). 404 item.not_found (also for items the user may not see).")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPut("/items/{id:guid}/playback-prefs", PutShowPrefsAsync)
            .WithTags("Playback")
            .WithName("setShowPlaybackPrefs")
            .WithSummary("Replace the track preferences of the signed-in user for a show. All fields null removes them, then the user's playbackPrefs apply.")
            .WithDescription("Choosing a track while playing an episode updates the same fields. 400 request.invalid (not a show, unknown language or mode). "
                + "404 item.not_found (also for items the user may not see).")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<ShowPrefsView>, ProblemHttpResult>> GetShowPrefsAsync(
        Guid id, ClaimsPrincipal user, ItemService items, IItemKinds kinds, IDbContextFactory<SnugshelfDbContext> contexts,
        CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        if (await CheckShowAsync(db, items, kinds, user, userId, id, cancellationToken) is { } problem)
            return problem;
        var prefs = await db.UserShowPrefs.AsNoTracking().Where(p => p.UserId == userId && p.ShowId == id)
            .Select(p => new ShowPrefsView(p.AudioLang, p.SubtitleMode, p.SubtitleLang)).SingleOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(prefs ?? new ShowPrefsView());
    }

    private static async Task<Results<Ok<ShowPrefsView>, ProblemHttpResult>> PutShowPrefsAsync(
        Guid id, ShowPrefsView body, ClaimsPrincipal user, ItemService items, IItemKinds kinds, IDbContextFactory<SnugshelfDbContext> contexts,
        IShowPrefsWriter writer, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var (prefs, error) = body.Normalize();
        if (prefs is null)
        {
            var fields = body.ProblemFields();
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, error!, text: fields[0].Text!, fields: fields);
        }
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            if (await CheckShowAsync(db, items, kinds, user, userId, id, cancellationToken) is { } problem)
                return problem;
        }
        await writer.ReplaceAsync(userId, id, prefs, cancellationToken);
        return TypedResults.Ok(prefs);
    }

    /// <summary>404, wenn der Aufrufer das Item nicht sieht, 400, wenn es keine Serie (Rolle <c>Series</c>, D165) ist, sonst <c>null</c>.</summary>
    private static async Task<ProblemHttpResult?> CheckShowAsync(
        SnugshelfDbContext db, ItemService items, IItemKinds kinds, ClaimsPrincipal user, Guid userId, Guid id, CancellationToken cancellationToken)
    {
        if (await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var kind = await db.VisibleItemsFor(viewer).Where(i => i.Id == id && i.RemovedAt == null).Select(i => (ItemKind?)i.Kind)
            .SingleOrDefaultAsync(cancellationToken);
        if (kind is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        return kinds.RoleOf(kind.Value) == ItemKindRole.Series ? null : ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Playback preferences are kept per show.",
                text: ProblemText.Of("problems.request.invalid.playback_prefs_not_show"));
    }

    private static async Task<Results<Ok<DecideResponse>, ProblemHttpResult>> DecideAsync(
        DecideRequest request, ClaimsPrincipal user, HttpContext context, DecideFlow flow, NetworkPolicy network, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId || SnugshelfClaims.DeviceId(user) is not { } deviceId
            || SnugshelfClaims.IssuedAtMsOf(user) is not { } issuedAtMs)
            return ApiProblem.NotSignedIn();
        var isRemote = !network.IsLocal(context.Connection.RemoteIpAddress);
        var result = await flow.DecideAsync(new DecideCaller(userId, deviceId, issuedAtMs, SnugshelfClaims.IsAdmin(user)), isRemote, request,
            cancellationToken);
        return result.Value is { } value ? TypedResults.Ok(value) : PlaybackProblems.From(result.Failure!);
    }
}

/// <summary>Abbildung eines <see cref="PlaybackFailure"/> auf eine Problem-Antwort.</summary>
public static class PlaybackProblems
{
    public static ProblemHttpResult From(PlaybackFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return ApiProblem.From(failure);
    }
}
