using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>Anmeldung mit Name und Passwort. <c>deviceId</c> aus dem Speicher des Clients (D56), sonst ein neues Device.</summary>
public sealed record LoginRequest(string? Username, string? Password, Guid? DeviceId, string? DeviceName, string? Platform, string? AppVersion);

public sealed record RefreshRequest(string? RefreshToken);

/// <summary>Ersteinrichtung (D18): Setup-Token aus Log oder <c>/config/setup-token</c>, dazu der erste Admin.</summary>
public sealed record SetupRequest(string? SetupToken, string? Username, string? Password);

public sealed record SetupResponse(Guid UserId);

/// <summary>
/// <c>POST /auth/login</c>, <c>/auth/refresh</c>, <c>/auth/logout</c>, <c>/auth/logout-all</c> und <c>POST /setup</c>
/// (ARCHITECTURE §7). Login und Setup prüfen ein Geheimnis: Policy <c>auth</c> und progressive Verzögerung (§11).
/// </summary>
public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var auth = api.MapGroup("/auth").WithTags("Auth");
        auth.MapPost("/login", LoginAsync)
            .WithName("login")
            .WithSummary("Sign in with user name and password. Pass the stored deviceId to keep the device (D56).")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        auth.MapPost("/refresh", RefreshAsync)
            .WithName("refresh")
            .WithSummary("Rotate the refresh token. Within the reuse interval the same successor comes back (D29).")
            .WithDescription("401 auth.refresh_revoked: sign in again. 401 auth.refresh_retry_unavailable: the answer was lost during a restart, sign in again.")
            .AllowAnonymous()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        auth.MapPost("/logout", LogoutAsync)
            .WithName("logout")
            .WithSummary("Sign out this device: its refresh tokens and access tokens stop working.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        auth.MapPost("/logout-all", LogoutAllAsync)
            .WithName("logoutAll")
            .WithSummary("Sign out on all devices (new token generation).")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapPost("/setup", SetupAsync)
            .WithTags("Auth")
            .WithName("setup")
            .WithSummary("First-time setup: create the first admin with the setup token (D18). 403 once an admin exists.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    private static async Task<Results<Ok<AuthTokens>, ProblemHttpResult>> LoginAsync(
        LoginRequest request, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        var result = await auth.LoginAsync(request.Username, request.Password,
            new DeviceInfo(request.DeviceId, request.DeviceName, request.Platform, request.AppVersion),
            context.Connection.RemoteIpAddress, cancellationToken);
        return ToResult(context, result);
    }

    private static async Task<Results<Ok<AuthTokens>, ProblemHttpResult>> RefreshAsync(
        RefreshRequest request, HttpContext context, AuthService auth, CancellationToken cancellationToken) =>
        ToResult(context, await auth.RefreshAsync(request.RefreshToken, context.Connection.RemoteIpAddress, cancellationToken));

    private static async Task<Results<NoContent, ProblemHttpResult>> LogoutAsync(ClaimsPrincipal user, AuthService auth, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId || SnugshelfClaims.DeviceId(user) is not { } deviceId)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.");
        await auth.LogoutAsync(userId, deviceId, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> LogoutAllAsync(
        ClaimsPrincipal user, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || !await auth.LogoutAllAsync(userId, context.Connection.RemoteIpAddress, cancellationToken))
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.");
        return TypedResults.NoContent();
    }

    private static async Task<Results<Created<SetupResponse>, ProblemHttpResult>> SetupAsync(
        SetupRequest request, HttpContext context, SetupService setup, CancellationToken cancellationToken)
    {
        var result = await setup.SetupAsync(request.SetupToken, request.Username, request.Password, context.Connection.RemoteIpAddress, cancellationToken);
        if (result.UserId is { } userId)
            return TypedResults.Created((string?)null, new SetupResponse(userId));
        if (result.RetryAfter is { } wait)
            return ThrottledProblem.Create(context, wait);
        return ApiProblem.Create(result.Status, result.Code!, result.Title!);
    }

    private static Results<Ok<AuthTokens>, ProblemHttpResult> ToResult(HttpContext context, AuthResult result)
    {
        if (result.Tokens is { } tokens)
        {
            // Tokens nie zwischenspeichern (Proxy, Browser).
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(tokens);
        }
        if (result.RetryAfter is { } wait)
            return ThrottledProblem.Create(context, wait);
        return ApiProblem.Create(result.Status, result.Code!, result.Title!);
    }
}
