using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Users;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>Body of <c>POST /recommendations</c>: a library item (<see cref="ItemId"/>) or a Discover title (<see cref="Kind"/> and <see cref="TmdbId"/>).</summary>
public sealed record RecommendationInput(Guid? ItemId, string? Kind, string? TmdbId, IReadOnlyList<Guid>? UserIds, string? Note);

/// <summary>
/// An open recommendation to the caller: <see cref="Item"/> when the caller sees a library item of the title, else
/// <see cref="Title"/> as Discover shows it (<c>null</c> while TMDB cannot be reached).
/// </summary>
public sealed record RecommendationView(Guid Id, UserBrief From, string? Note, DateTimeOffset CreatedAt, DiscoverKind Kind, string TmdbId, ItemCard? Item,
    DiscoverEntry? Title);

/// <summary>
/// Recommendations between users (D155 (g)): possible recipients of a title, sending to several users at once, the own
/// open recommendations (For you, a library's Regal tab) and dismissing them. Every signed-in user.
/// </summary>
public static class RecommendationEndpoints
{
    private const int MaxParallelTitles = 4;

    public static RouteGroupBuilder MapRecommendationEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/recommendations").WithTags("Recommendations").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        group.MapGet("/recipients", RecipientsAsync)
            .WithName("listRecommendationRecipients")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("Users the caller can recommend a title to, by name: active users except the caller who can see it. For a library item (itemId) "
                + "they must see a library item of that title, for a Discover title (kind, tmdbId) its age rating must fit them. "
                + "alreadyRecommended = the caller's earlier recommendation to that user is still open.")
            .WithDescription("400 request.invalid: neither itemId nor kind and tmdbId. 400 discover.id_invalid: bad kind or tmdbId. "
                + "400 recommendation.no_tmdb_id: the item has no TMDB id. 400 recommendation.kind_unsupported: not a movie or show. "
                + "404 item.not_found, 404 discover.not_found: unknown or not visible. 503 metadata.provider_unavailable: TMDB cannot be reached.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapPost("/", SendAsync)
            .WithName("sendRecommendation")
            .WithSummary($"Recommend a library item or a Discover title to 1 to {RecommendationService.MaxRecipients} users with an optional note "
                + $"(trimmed, at most {Recommendation.MaxNoteLength} characters). One result per distinct user: code null = sent (recommendationId), "
                + "recommendation.recipient_invalid = unknown, the caller or cannot see the title, recommendation.duplicate = the caller's earlier "
                + "recommendation of this title to that user is still open. Each recipient gets a notification of kind recommendation.")
            .WithDescription("400 request.invalid: neither itemId nor kind and tmdbId. 400 recommendation.targets_invalid: no users or too many. "
                + "400 recommendation.note_invalid: note too long. 400 discover.id_invalid, 400 recommendation.no_tmdb_id, 400 recommendation.kind_unsupported, "
                + "404 item.not_found, 404 discover.not_found, 503 metadata.provider_unavailable as for the recipients.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapGet("/", ListAsync)
            .WithName("listRecommendations")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary($"The caller's open recommendations, newest first, at most {RecommendationService.MaxListed}: only titles the caller can still see, "
                + "as the visible library item (item) when there is one, else as the Discover title within the caller's age rating. "
                + "libraryId = only titles whose visible library item stands in that library.");
        group.MapPost("/{id:guid}/dismiss", DismissAsync)
            .WithName("dismissRecommendation")
            .WithSummary("Dismiss an own recommendation; it no longer shows, and its sender may recommend the title again.")
            .WithDescription("404 recommendation.not_found: unknown or not addressed to the caller.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<RecommendationRecipientView>>, StatusCodeHttpResult, ProblemHttpResult>> RecipientsAsync(
        HttpContext context, ClaimsPrincipal user, ItemService items, DiscoverService discover, RecommendationService recommendations, CancellationToken cancellationToken,
        Guid? itemId = null, string? kind = null, string? tmdbId = null)
    {
        if (await ReviewEndpoints.ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var target = await TargetAsync(viewer, itemId, kind, tmdbId, discover, recommendations, cancellationToken);
        if (target.Value is not { } resolved)
            return ApiProblem.Create(target.Status, target.Code!, target.Message!);
        return ImageEtag.Cached(context, await recommendations.RecipientsAsync(viewer, resolved, cancellationToken));
    }

    private static async Task<Results<Ok<RecommendationSendView>, ProblemHttpResult>> SendAsync(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RecommendationInput? request, ClaimsPrincipal user, ItemService items, DiscoverService discover,
        RecommendationService recommendations, CancellationToken cancellationToken)
    {
        if (await ReviewEndpoints.ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var target = await TargetAsync(viewer, request?.ItemId, request?.Kind, request?.TmdbId, discover, recommendations, cancellationToken);
        if (target.Value is not { } resolved)
            return ApiProblem.Create(target.Status, target.Code!, target.Message!);
        var result = await recommendations.SendAsync(viewer, resolved, request?.UserIds, request?.Note, cancellationToken);
        return result.Value is { } sent ? TypedResults.Ok(sent) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Ok<IReadOnlyList<RecommendationView>>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        HttpContext context, ClaimsPrincipal user, ItemService items, DiscoverService discover, IDiscoverTitles titles, RecommendationService recommendations,
        CancellationToken cancellationToken, Guid? libraryId = null)
    {
        if (await ReviewEndpoints.ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var entries = await recommendations.ListAsync(viewer, libraryId, cancellationToken);
        var cards = (await items.CardsAsync(viewer, [.. entries.Select(e => e.ItemId).OfType<Guid>()], cancellationToken)).ToDictionary(c => c.Id);
        var discoverOnly = entries.Where(e => e.ItemId is null).Select(e => (e.Kind, e.TmdbId)).Distinct().ToList();
        var fetched = new TmdbDiscoverItem?[discoverOnly.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, discoverOnly.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelTitles, CancellationToken = cancellationToken },
            async (index, token) =>
            {
                var (titleKind, titleId) = discoverOnly[index];
                var title = await titles.GetTitleAsync(titleKind, titleId, false, token);
                if (title.Value is { } t)
                    fetched[index] = new TmdbDiscoverItem(titleKind, titleId, t.Title, t.Year, t.Overview, t.PosterPath, null);
            });
        var annotated = await discover.AnnotateAsync(viewer, [.. fetched.OfType<TmdbDiscoverItem>()], cancellationToken);
        var discoverEntries = annotated.ToDictionary(e => (e.Kind, e.TmdbId));
        return ImageEtag.Cached<IReadOnlyList<RecommendationView>>(context, [.. entries.Select(e => new RecommendationView(
            e.Id, e.From, e.Note, e.CreatedAt, e.Kind, e.TmdbId,
            e.ItemId is { } id ? cards.GetValueOrDefault(id) : null,
            e.ItemId is null ? discoverEntries.GetValueOrDefault((e.Kind, e.TmdbId)) : null))]);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DismissAsync(
        Guid id, ClaimsPrincipal user, RecommendationService recommendations, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return await recommendations.DismissAsync(userId, id, cancellationToken)
            ? TypedResults.NoContent()
            : ApiProblem.Create(StatusCodes.Status404NotFound, SocialErrors.RecommendationNotFound, "Recommendation not found.");
    }

    /// <summary>The library item when <paramref name="itemId"/> is given, else the Discover title with its age rating from the TMDB details.</summary>
    private static async Task<SocialResult<RecommendationTarget>> TargetAsync(ItemViewer viewer, Guid? itemId, string? kind, string? tmdbId,
        DiscoverService discover, RecommendationService recommendations, CancellationToken cancellationToken)
    {
        if (itemId is { } id)
            return await recommendations.ItemTargetAsync(viewer, id, cancellationToken);
        if (kind is null && tmdbId is null)
            return SocialResult<RecommendationTarget>.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Give itemId, or kind and tmdbId.");
        if (!Enum.TryParse<DiscoverKind>(kind, true, out var k) || !Enum.IsDefined(k) || !DiscoverService.IsTmdbId(tmdbId))
            return SocialResult<RecommendationTarget>.Fail(StatusCodes.Status400BadRequest, DiscoverService.TmdbIdInvalidCode, "kind is movie or show, tmdbId a positive number.");
        var details = await discover.DetailsAsync(viewer, k, tmdbId!, cancellationToken);
        if (details.Value is not { } title)
            return SocialResult<RecommendationTarget>.Fail(details.Status, details.Code!, details.Message!);
        if (!viewer.IsAdmin && !viewer.AllowsRating(title.AgeRating))
            return SocialResult<RecommendationTarget>.Fail(StatusCodes.Status404NotFound, DiscoverService.NotFoundCode, "TMDB does not know this title.");
        return SocialResult<RecommendationTarget>.Ok(new RecommendationTarget(k, title.TmdbId, title.Title, title.AgeRating, false));
    }
}
