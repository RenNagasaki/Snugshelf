using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Own API keys under <c>/users/me/api-keys</c> (D138 decision 4): every key is a device of its own (platform
/// <c>api-key</c>), acts never as admin and cannot manage the account (policy <c>interactive</c>).
/// </summary>
public static class ApiKeyEndpoints
{
    public const string Tag = "Devices";

    public static RouteGroupBuilder MapApiKeyEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var keys = api.MapGroup("/users/me/api-keys").WithTags(Tag).RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        keys.MapGet("", List)
            .WithName("listApiKeys")
            .WithSummary("The own API keys that are not deleted, oldest first. valid is false after a sign-out on all devices, "
                + "a password change, a disable or a revoked device: such a key can only be deleted. lastUsedAt is the last "
                + "activity of the key's device, recorded at most once per hour.")
            .WithDescription("403 auth.api_key_forbidden: called with an API key.")
            .Produces<IReadOnlyList<ApiKeyView>>();
        keys.MapPost("", Create)
            .WithName("createApiKey")
            .WithSummary("Create an API key with its own device. The key is only in this answer (Cache-Control: no-store); "
                + "send it as Authorization: Bearer <key>. It acts as a non-admin user, also for an admin, and allows one "
                + "playback session at a time.")
            .WithDescription("400 request.invalid: name empty, longer than 64 characters or with control or format characters (zero-width joiner and non-joiner allowed). "
                + "409 apikey.limit_reached: 25 keys exist. 403 auth.api_key_forbidden: called with an API key.")
            .Produces<ApiKeyCreated>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        keys.MapDelete("/{id:guid}", Delete)
            .WithName("deleteApiKey")
            .WithSummary("Delete an own API key: its device is revoked, its sessions end and the key stops working at once.")
            .WithDescription("404 device.not_found: unknown, deleted or another user's key. 403 auth.api_key_forbidden: called with an API key.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<ApiKeyView>>, ProblemHttpResult>> List(
        ClaimsPrincipal user, ApiKeyService keys, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return TypedResults.Ok(await keys.ListAsync(userId, cancellationToken));
    }

    private static async Task<Results<Created<ApiKeyCreated>, ProblemHttpResult>> Create(
        CreateApiKeyRequest request, ClaimsPrincipal user, HttpContext context, ApiKeyService keys, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await keys.CreateAsync(userId, request.Name, context.Connection.RemoteIpAddress, cancellationToken);
        if (result.Key is not { } created)
            return ApiProblem.Create(result.Status, result.Code!, result.Title!);
        // The plaintext key appears only in this answer.
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Created((string?)null, created);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Delete(
        Guid id, ClaimsPrincipal user, HttpContext context, ApiKeyService keys, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return await keys.DeleteAsync(userId, id, context.Connection.RemoteIpAddress, cancellationToken)
            ? TypedResults.NoContent()
            : DeviceEndpoints.NotFound();
    }
}
