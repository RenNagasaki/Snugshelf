using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>Ein Hub der Startseite: Titel übersetzt der Client über <c>browse.hubs.&lt;key&gt;</c> (mit Bibliotheksname).</summary>
public sealed record HomeHubView(string Key, Guid? LibraryId, IReadOnlyList<ItemCard> Items);

public sealed record HomeView(IReadOnlyList<HomeHubView> Hubs);

/// <summary>
/// <c>GET /home</c> (ARCHITECTURE §7 „Home“, M2 Welle 0b): sammelt die <c>IHomeHub</c>s (<c>Data/Home</c>, je Modul
/// registriert) und baut ihre Karten in einer Abfrage über <c>ItemService.CardsAsync</c> (nur sichtbare). Umsetzung
/// Plan <c>m2-browse</c>, bis dahin 501.
/// </summary>
public static class HomeEndpoints
{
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
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static ProblemHttpResult Home() => ApiProblem.NotImplemented();
}
