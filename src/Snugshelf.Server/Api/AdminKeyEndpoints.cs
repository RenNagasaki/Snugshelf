using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Keys;

namespace Snugshelf.Server.Api;

/// <summary>Sofort-Rotation. <c>revokeLogins</c> fehlt = <c>true</c> (D33).</summary>
public sealed record RotateKeysRequest(string? Password, bool? RevokeLogins);

/// <summary><c>POST /api/v1/admin/keys/rotate</c> (D33, ARCHITECTURE §9 „Schlüssel“, M0 T12), nur Policy <c>admin</c>.</summary>
public static class AdminKeyEndpoints
{
    public static RouteGroupBuilder MapAdminKeyEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var keys = api.MapGroup("/admin/keys").WithTags("Admin").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        keys.MapPost("/rotate", RotateAsync)
            .WithName("rotateKeys")
            .WithSummary("Rotate the signing keys immediately (D33): all access tokens and signed image URLs stop working at once. " +
                "With revokeLogins=true (default) every sign-in and API key of every user ends as well, the caller's included.")
            .WithDescription("403 auth.invalid_credentials: the password is wrong. Without revokeLogins clients refresh after auth.token_revoked.")
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    private static async Task<Results<Ok<KeysRotatedView>, ProblemHttpResult>> RotateAsync(
        RotateKeysRequest request, ClaimsPrincipal user, HttpContext context, KeyRotationService rotation, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.");
        var result = await rotation.RotateNowAsync(actorId, request.Password, request.RevokeLogins ?? true,
            context.Connection.RemoteIpAddress, cancellationToken);
        if (result.Value is { } view)
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(view);
        }
        return result.RetryAfter is { } wait
            ? ThrottledProblem.Create(context, wait)
            : ApiProblem.Create(result.Status, result.Code!, result.Title!);
    }
}
