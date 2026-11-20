using Snugshelf.Core.Items;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Api;

/// <summary>Land mit Freigabe-Tabelle (<c>ContentRating</c> → <c>AgeRating</c>), ISO 3166-1 Alpha-2.</summary>
public sealed record RatingCountryView(string Code);

public sealed record RatingCountriesView(IReadOnlyList<RatingCountryView> Countries);

/// <summary>
/// <c>GET /libraries/rating-countries</c>: Auswahl für <c>RatingCountry</c> einer Bibliothek (Admin-Seite „Bibliotheken“).
/// Die Liste kommt aus <see cref="IRatingCountryCatalog"/>, bis Plan <c>m1-age</c> leer. Nur Admins.
/// </summary>
public static class LibraryRatingEndpoints
{
    public static RouteGroupBuilder MapLibraryRatingEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/libraries/rating-countries", (IRatingCountryCatalog catalog) =>
                TypedResults.Ok(new RatingCountriesView([.. catalog.Countries.Select(c => new RatingCountryView(c))])))
            .WithTags("Libraries")
            .WithName("listRatingCountries")
            .WithSummary("Countries with an age rating table, for a library's RatingCountry.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }
}

/// <summary>Bis Plan <c>m1-age</c>: keine Freigabe-Tabelle.</summary>
public sealed class NoRatingCountries : IRatingCountryCatalog
{
    public static NoRatingCountries Instance { get; } = new();

    public IReadOnlyList<string> Countries { get; } = [];
}
