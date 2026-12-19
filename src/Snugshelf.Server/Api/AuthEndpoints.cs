using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>Anmeldung mit Name und Passwort. <c>deviceId</c> aus dem Speicher des Clients (D56), sonst ein neues Device.</summary>
public sealed record LoginRequest(string? Username, string? Password, Guid? DeviceId, string? DeviceName, string? Platform, string? AppVersion);

public sealed record RefreshRequest(string? RefreshToken);

/// <summary>Ersteinrichtung (D18): Setup-Token aus Log oder <c>/config/setup-token</c>, dazu der erste Admin.</summary>
public sealed record SetupRequest(string? SetupToken, string? Username, string? Password);

public sealed record SetupResponse(Guid UserId);

/// <summary>Neues Passwort per Reset-Code (D42). Der Code kommt aus dem Fragment des Links oder vom Admin.</summary>
public sealed record ResetRequest(string? Code, string? Password);

/// <summary>Einladung annehmen (D42): Code und das neue Konto.</summary>
public sealed record InviteRedeemRequest(string? Code, string? Username, string? Password);

public sealed record InviteRedeemResponse(Guid UserId);

/// <summary>Preview of an open invitation (D155 (o)): the code in the body, never in the path (ARCHITECTURE "User lifecycle").</summary>
public sealed record InvitePreviewRequest(string? Code);

/// <summary>
/// <c>POST /auth/login</c>, <c>/auth/refresh</c>, <c>/auth/logout</c>, <c>/auth/logout-all</c>, <c>/auth/reset</c>,
/// <c>/auth/invite</c> und <c>POST /setup</c> (ARCHITECTURE §7). Login, Setup und die Codes prüfen ein Geheimnis:
/// Policy <c>auth</c> und progressive Verzögerung (§11).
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
            .WithDescription("503 server.unavailable with Retry-After: the sign-in kept colliding with concurrent changes of the account; send it again after Retry-After seconds.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .AddOpenApiOperationTransformer(RetryAfterOn503Documented);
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
            .WithDescription("403 auth.api_key_forbidden: called with an API key.")
            .RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        auth.MapPost("/logout-all", LogoutAllAsync)
            .WithName("logoutAll")
            .WithSummary("Sign out on all devices (new token generation); every API key of the user becomes invalid.")
            .WithDescription("403 auth.api_key_forbidden: called with an API key.")
            .RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        auth.MapPost("/reset", ResetAsync)
            .WithName("redeemResetCode")
            .WithSummary("Set a new password with a reset code (D42). All sign-ins of the user end.")
            .WithDescription("400 auth.code_invalid: unknown, expired or already used. A disabled user stays disabled.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        auth.MapPost("/invite/preview", PreviewInviteAsync)
            .WithName("previewInvitation")
            .WithSummary("Preview an open invitation for the redeem form: the preset name and whether a preset picture waits (D155 (o)).")
            .WithDescription("The code travels in the body, never in the path. 400 auth.code_invalid: unknown, expired, already used or missing. Throttled like redeeming: a refused preview counts as a failed attempt.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .Produces<InvitePreview>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        auth.MapPost("/invite", RedeemInviteAsync)
            .WithName("redeemInvitation")
            .WithSummary("Accept an invitation: create the account with the invitation code (D42).")
            .WithDescription("400 auth.code_invalid: unknown, expired or already used. 409 user.name_taken: the code stays valid.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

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
            return ApiProblem.NotSignedIn();
        await auth.LogoutAsync(userId, deviceId, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> LogoutAllAsync(
        ClaimsPrincipal user, HttpContext context, AuthService auth, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || !await auth.LogoutAllAsync(userId, context.Connection.RemoteIpAddress, cancellationToken))
            return ApiProblem.NotSignedIn();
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

    private static async Task<Results<NoContent, ProblemHttpResult>> ResetAsync(
        ResetRequest request, HttpContext context, AccountCodeService codes, CancellationToken cancellationToken)
    {
        var result = await codes.RedeemResetAsync(request.Code, request.Password, context.Connection.RemoteIpAddress, cancellationToken);
        if (result.UserId is not null)
            return TypedResults.NoContent();
        return result.RetryAfter is { } wait ? ThrottledProblem.Create(context, wait) : ApiProblem.Create(result.Status, result.Code!, result.Title!);
    }

    private static async Task<Results<Ok<InvitePreview>, ProblemHttpResult>> PreviewInviteAsync(
        InvitePreviewRequest request, HttpContext context, AccountCodeService codes, CancellationToken cancellationToken)
    {
        var (preview, error) = await codes.PreviewInviteAsync(request.Code, context.Connection.RemoteIpAddress, cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        if (preview is not null)
            return TypedResults.Ok(preview);
        return error!.RetryAfter is { } wait ? ThrottledProblem.Create(context, wait) : ApiProblem.Create(error.Status, error.Code!, error.Title!);
    }

    private static async Task<Results<Created<InviteRedeemResponse>, ProblemHttpResult>> RedeemInviteAsync(
        InviteRedeemRequest request, HttpContext context, AccountCodeService codes, CancellationToken cancellationToken)
    {
        var result = await codes.RedeemInviteAsync(request.Code, request.Username, request.Password, context.Connection.RemoteIpAddress, cancellationToken);
        if (result.UserId is { } userId)
            return TypedResults.Created((string?)null, new InviteRedeemResponse(userId));
        return result.RetryAfter is { } wait ? ThrottledProblem.Create(context, wait) : ApiProblem.Create(result.Status, result.Code!, result.Title!);
    }

    /// <summary>Token-Paar oder Problem, gemeinsam für Login, Refresh und den eigenen Passwortwechsel.</summary>
    internal static Results<Ok<AuthTokens>, ProblemHttpResult> ToResult(HttpContext context, AuthResult result)
    {
        if (result.Tokens is { } tokens)
        {
            // Tokens nie zwischenspeichern (Proxy, Browser).
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(tokens);
        }
        if (result.RetryAfter is { } wait)
            ApiProblem.SetRetryAfter(context.Response, wait);
        return ApiProblem.Create(result.Status, result.Code!, result.Title!);
    }

    internal static Task RetryAfterOn503Documented(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.Responses?.TryGetValue("503", out var response) == true && response is OpenApiResponse concrete)
        {
            concrete.Headers ??= new Dictionary<string, IOpenApiHeader>();
            concrete.Headers["Retry-After"] = new OpenApiHeader
            {
                Description = "Seconds to wait before sending the request again.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.Integer },
            };
        }
        return Task.CompletedTask;
    }
}
