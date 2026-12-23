using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Appearance;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/appearance</c> (D116): Lesen ohne Anmeldung, damit Web und Apps schon die Anmeldeseite im Design des Servers zeigen.
/// Ersetzen nur Admins.
/// </summary>
public static class AppearanceEndpoints
{
    public static RouteGroupBuilder MapAppearanceEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/appearance").WithTags("Appearance");
        group.MapGet("", GetAsync)
            .WithName("getAppearance")
            .WithSummary("The server's appearance: accent, mode, corners, heading font, display name and home page blocks.")
            .WithDescription("Values are keys (accent lilac|mint|sky|coral|honey|pink, mode dark|light, corners square|soft|round, "
                + "headings expressive|neutral). A client that does not know a key keeps its default. Readable without sign-in.")
            .AllowAnonymous();
        group.MapPut("", ReplaceAsync)
            .WithName("replaceAppearance")
            .WithSummary("Replace the server's appearance for all clients.")
            .WithDescription("400 request.invalid: unknown key or serverName longer than 60 characters. An empty serverName means the product name.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }

    private static async Task<Ok<AppearanceView>> GetAsync(AppearanceService appearance, CancellationToken cancellationToken) =>
        TypedResults.Ok(await appearance.GetAsync(cancellationToken));

    private static async Task<Results<Ok<AppearanceView>, ProblemHttpResult>> ReplaceAsync(AppearanceUpdate request,
        AppearanceService appearance, CancellationToken cancellationToken)
    {
        var (view, error) = await appearance.ReplaceAsync(request, cancellationToken);
        return view is not null
            ? TypedResults.Ok(view)
            : ApiProblem.Create(StatusCodes.Status400BadRequest, error!.Code, error.Message, text: error.Text!);
    }
}
