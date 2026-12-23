using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Device management (D138 decision 6): own devices under <c>/users/me/devices</c> (policy <c>interactive</c>) and all
/// devices under <c>/devices</c> (policy <c>admin</c>). Revoking an API key device deletes its key.
/// </summary>
public static class DeviceEndpoints
{
    public static RouteGroupBuilder MapDeviceEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var own = api.MapGroup("/users/me/devices").WithTags(ApiKeyEndpoints.Tag).RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        own.MapGet("", ListOwn)
            .WithName("listOwnDevices")
            .WithSummary("The own devices, including the devices of API keys that are not deleted. current marks the calling "
                + "device, apiKeyId an API key device. lastSeenAt is recorded at most once per hour.")
            .WithDescription("403 auth.api_key_forbidden: called with an API key.")
            .Produces<IReadOnlyList<DeviceView>>();
        own.MapDelete("/{id:guid}", RevokeOwn)
            .WithName("revokeOwnDevice")
            .WithSummary("Revoke an own device: its sign-ins and sessions end at once. Revoking the calling device works like "
                + "a sign-out; revoking an API key device deletes the key.")
            .WithDescription("404 device.not_found: unknown device or another user's device. 403 auth.api_key_forbidden: called with an API key.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var admin = api.MapGroup("/devices").WithTags("Admin").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        admin.MapGet("", ListAll)
            .WithName("listDevices")
            .WithSummary("Devices of all users or of userId, newest lastSeenAt first, in pages of limit (default 50, at most 200) "
                + "with nextCursor. Without includeRevoked only devices that are not revoked; includeRevoked=true also lists "
                + "revoked devices, those of deleted API keys marked apiKeyDeleted.")
            .WithDescription("400 request.invalid: invalid cursor or limit.")
            .Produces<DevicePage>()
            .ProducesProblem(StatusCodes.Status400BadRequest);
        admin.MapDelete("/{id:guid}", Revoke)
            .WithName("revokeDevice")
            .WithSummary("Revoke any user's device: its sign-ins and sessions end at once; an API key device loses its key. "
                + "Revoking an already revoked device changes nothing.")
            .WithDescription("404 device.not_found: unknown device.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    internal static ProblemHttpResult NotFound() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.DeviceNotFound, "The device does not exist.");

    private static async Task<Results<Ok<IReadOnlyList<DeviceView>>, ProblemHttpResult>> ListOwn(
        ClaimsPrincipal user, DeviceService devices, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return TypedResults.Ok(await devices.ListOwnAsync(userId, SnugshelfClaims.DeviceId(user), cancellationToken));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> RevokeOwn(
        Guid id, ClaimsPrincipal user, HttpContext context, DeviceService devices, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return await devices.RevokeAsync(id, userId, userId, context.Connection.RemoteIpAddress, cancellationToken) == DeviceRevokeOutcome.NotFound
            ? NotFound()
            : TypedResults.NoContent();
    }

    private static async Task<Results<Ok<DevicePage>, ProblemHttpResult>> ListAll(
        Guid? userId, bool? includeRevoked, string? cursor, int? limit, DeviceService devices, CancellationToken cancellationToken) =>
        await devices.ListAllAsync(userId, includeRevoked ?? false, cursor, limit, cancellationToken) is { } page
            ? TypedResults.Ok(page)
            : ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest,
                $"The cursor is invalid or the limit is not between 1 and {DeviceService.MaxLimit}.",
                text: ProblemText.Of("problems.request.invalid.auth_device_page", ("max", DeviceService.MaxLimit)));

    private static async Task<Results<NoContent, ProblemHttpResult>> Revoke(
        Guid id, ClaimsPrincipal user, HttpContext context, DeviceService devices, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        return await devices.RevokeAsync(id, null, actorId, context.Connection.RemoteIpAddress, cancellationToken) == DeviceRevokeOutcome.NotFound
            ? NotFound()
            : TypedResults.NoContent();
    }
}
