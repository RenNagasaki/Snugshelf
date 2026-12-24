using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Addons.OpenApi;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Addons.Api;

/// <summary>
/// Admin API of the addons (ADDONS.md 10, work package scope items 6, 7 and 15): <c>GET /addons</c>,
/// <c>PUT /addons/{id}/enabled</c>, <c>GET /addons/{id}/openapi.json</c> and the install routes of
/// <see cref="AddonInstallEndpoints"/>. Host routes below an addon id run ahead of the addon endpoints.
/// </summary>
public static class AddonAdminEndpoints
{
    // Ahead of the addon endpoints: an addon pattern starting with a parameter would otherwise win on its literal id.
    internal const int BeforeAddonEndpoints = -1;

    internal const string StatusValues = "Status values: loaded, failed, disabled, missing, installed (loads at the next start), " +
        "awaitingConfirmation (unsigned or its key lost trust; loads only after POST /addons/{id}/confirm).";

    public static IServiceCollection AddSnugshelfAddonAdmin(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IAddonAdminService, AddonAdminService>();
        services.AddSingleton<IAddonOpenApiDocument, AddonOpenApiDocument>();
        return services;
    }

    public static RouteGroupBuilder MapAddonAdminEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var addons = api.MapGroup("/addons").WithTags("Addons").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        addons.MapGet("", ListAsync)
            .WithName("listAddons")
            .WithSummary("Every installed addon with its load status, manifest data, trust, pending version, pending removal, found update and " +
                "whether a restart is allowed or pending.")
            .WithDescription(StatusValues + " restartPending (per addon and overall): an enabled value changed since this start, the status is " +
                "installed, a confirmed pending version of an enabled addon waits, or the removal is pending. pendingAwaitingConfirmation: the pending " +
                "version waits for POST /addons/{id}/confirm (unsigned and not confirmed, or its key is no longer trusted).")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        addons.MapPut("/{id}/enabled", SetEnabledAsync)
            .WithName("setAddonEnabled")
            .WithSummary("Enable or disable an addon. Takes effect at the next start (restartPending); writes the audit entry AddonEnabled or AddonDisabled.")
            .WithDescription("400 request.invalid: enabled is missing. 404 addon.not_found: no addon with this id is installed. " +
                "409 addon.busy: another change to this addon is running.")
            .WithOrder(BeforeAddonEndpoints)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        addons.MapGet("/{id}/openapi.json", GetOpenApi)
            .WithName("getAddonOpenApi")
            .WithSummary("The OpenAPI document of a loaded addon's endpoints below /api/v1/addons/{id}/.")
            .WithDescription("404 addon.not_found: the addon is unknown or not loaded in this start.")
            .WithOrder(BeforeAddonEndpoints)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        AddonInstallEndpoints.Map(addons);
        api.MapAddonRepositoryEndpoints();
        return api;
    }

    private static async Task<Ok<AddonListView>> ListAsync(IAddonAdminService admin, CancellationToken cancellationToken) =>
        TypedResults.Ok(await admin.ListAsync(cancellationToken));

    private static async Task<Results<Ok<AddonView>, ProblemHttpResult>> SetEnabledAsync(
        string id, SetAddonEnabledRequest request, ClaimsPrincipal user, HttpContext context, IAddonAdminService admin,
        CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        if (request.Enabled is not { } enabled)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "enabled is required.",
                text: ProblemText.Of("problems.request.invalid.addons_enabled_required"));
        var outcome = await admin.SetEnabledAsync(id, enabled, actorId, context.Connection.RemoteIpAddress, cancellationToken);
        return outcome.Value is { } view ? TypedResults.Ok(view) : AddonInstallEndpoints.Problem(outcome.Problem!, id);
    }

    private static Results<Ok<JsonObject>, ProblemHttpResult> GetOpenApi(string id, AddonRegistry registry, IAddonOpenApiDocument documents) =>
        registry.Find(id) is { } addon ? TypedResults.Ok(documents.Build(addon)) : NotFound(id);

    private static ProblemHttpResult NotFound(string id) =>
        ApiProblem.Create(StatusCodes.Status404NotFound, AddonErrors.NotFound, "No such addon.", text: ProblemText.Of("problems.addon.not_found"),
            extensions: AddonErrors.Concerning(id));
}
