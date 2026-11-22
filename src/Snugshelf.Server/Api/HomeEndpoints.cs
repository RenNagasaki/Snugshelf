using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>Ein Hub der Startseite: Titel übersetzt der Client über <c>browse.hubs.&lt;key&gt;</c> (mit Bibliotheksname).</summary>
public sealed record HomeHubView(string Key, Guid? LibraryId, IReadOnlyList<ItemCard> Items);

public sealed record HomeView(IReadOnlyList<HomeHubView> Hubs);

/// <summary>
/// <c>GET /home</c> (ARCHITECTURE §7 „Home“, M2 Welle 0b): sammelt die <c>IHomeHub</c>s (<c>Data/Home</c>, je Modul
/// registriert) nach <c>Order</c> und baut ihre Karten in einer Abfrage über <c>ItemService.CardsAsync</c> (nur
/// sichtbare, Reihenfolge des Hubs). Hubs ohne sichtbare Karte fallen weg. <c>ETag</c> über <c>ImageEtag</c> (Plan <c>m2-browse</c>).
/// </summary>
public static class HomeEndpoints
{
    /// <summary>Höchstens so viele Items je Hub.</summary>
    public const int HubLimit = 20;

    public static RouteGroupBuilder MapHomeEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/home", Home)
            .WithTags("Home")
            .WithName("getHome")
            .WithSummary("Start page hubs (recently added per library; continue watching and next episode with M3, leaving soon with M4) as item cards. ETag over the content.")
            .RequireAuthorization()
            .Produces<HomeView>()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<Results<Ok<HomeView>, StatusCodeHttpResult, ProblemHttpResult>> Home(
        HttpContext context, ClaimsPrincipal user, ItemService service, IEnumerable<IHomeHub> hubs, IDbContextFactory<SnugshelfDbContext> contexts,
        TimeProvider time, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await service.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var home = new HomeContext(time.GetUtcNow(), HubLimit);
        var results = new List<HomeHubResult>();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            foreach (var hub in hubs.OrderBy(h => h.Order))
                results.AddRange(await hub.GetAsync(db, viewer, home, cancellationToken));
        }
        var cards = (await service.CardsAsync(viewer, [.. results.SelectMany(r => r.ItemIds)], cancellationToken)).ToDictionary(c => c.Id);
        var view = new HomeView([.. results
            .Select(r => new HomeHubView(r.Key, r.LibraryId, [.. r.ItemIds.Distinct().Where(cards.ContainsKey).Select(id => cards[id])]))
            .Where(h => h.Items.Count > 0)]);
        return ImageEtag.OkOrNotModified(context, view).Result switch
        {
            Ok<HomeView> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };
    }
}
