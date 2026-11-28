using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Settings;

namespace Snugshelf.Server.Api;

/// <summary><c>/server-settings</c> (D120): Einstellungen des Servers, die der Admin zur Laufzeit ändert. Nur Admins.</summary>
public static class ServerSettingsEndpoints
{
    public static RouteGroupBuilder MapServerSettingsEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/server-settings").WithTags("Server settings").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        group.MapGet("", GetAsync)
            .WithName("getServerSettings")
            .WithSummary("Settings of the server that admins change at runtime.")
            .WithDescription("metadataLanguage: TMDB language for libraries without their own (Library.Settings.Language), default en-US.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        group.MapPut("", ReplaceAsync)
            .WithName("replaceServerSettings")
            .WithSummary("Replace the server settings.")
            .WithDescription("400 request.invalid: metadataLanguage is not a tag like de or de-DE. A change does not refresh metadata, "
                + "run a library refresh for that.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }

    private static async Task<Ok<ServerSettingsView>> GetAsync(ServerSettingsService settings, CancellationToken cancellationToken) =>
        TypedResults.Ok(await settings.GetAsync(cancellationToken));

    private static async Task<Results<Ok<ServerSettingsView>, ProblemHttpResult>> ReplaceAsync(ServerSettingsUpdate request,
        ServerSettingsService settings, CancellationToken cancellationToken)
    {
        var (view, error) = await settings.ReplaceAsync(request, cancellationToken);
        return view is not null
            ? TypedResults.Ok(view)
            : ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, error!);
    }
}
