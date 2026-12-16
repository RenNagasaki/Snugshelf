using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Settings;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>GET /server/contact</c> (VIEWS.md 8.2, guideline 1.2): the admin contact of the server settings for every signed-in
/// user, shown as a contact line in the own settings.
/// </summary>
public static class ServerContactEndpoints
{
    public static RouteGroupBuilder MapServerContactEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/server/contact", ContactAsync)
            .WithTags("Server settings")
            .WithName("getServerContact")
            .WithSummary("The admin contact an admin set in the server settings (adminContact), null = none. Clients show it as a contact line in the own settings.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<Ok<ServerContactView>> ContactAsync(ServerSettingsService settings, CancellationToken cancellationToken) =>
        TypedResults.Ok(await settings.ContactAsync(cancellationToken));
}
