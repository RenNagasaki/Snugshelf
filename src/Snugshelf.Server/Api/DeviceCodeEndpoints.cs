using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Auth;
using Snugshelf.Server.DeviceCodes;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Device code login (D138 decision 7, modeled on RFC 8628 with Snugshelf problem+json errors): the device starts and
/// polls anonymously, a signed-in person looks up, approves or denies the user code under <c>/link</c>.
/// </summary>
public static class DeviceCodeEndpoints
{
    public static RouteGroupBuilder MapDeviceCodeEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var codes = api.MapGroup("/auth/device-code").WithTags("Auth");
        codes.MapPost("", StartAsync)
            .WithName("startDeviceCode")
            .WithSummary("Start a device code sign-in. Show userCode and verificationUri (or verificationUriComplete as a QR "
                + "code), then poll the token endpoint every interval seconds until expiresIn seconds have passed.")
            .WithDescription("400 request.invalid: deviceName missing, deviceName or appVersion with control or format characters (zero-width joiner and non-joiner allowed), platform not lowercase [a-z0-9-] of 1 to 40 characters, "
                + "or api-key or web. 429 auth.too_many_attempts: too many open codes from this network or in total.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .Produces<DeviceCodeStarted>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        codes.MapPost("/token", TokenAsync)
            .WithName("pollDeviceCode")
            .WithSummary("Poll for the sign-in of a device code. 200 carries the token pair of the new device, exactly once.")
            .WithDescription("400 auth.device_code_pending: not approved yet. 400 auth.device_code_slow_down: polled before "
                + "interval passed, add 5 seconds to the interval. 400 auth.device_code_denied: denied. "
                + "400 auth.device_code_invalid: unknown, expired, already redeemed or the approval is no longer valid. "
                + "503 server.unavailable with Retry-After: the redemption kept colliding with concurrent changes of the "
                + "approver's account; the code stays approved, poll again at the interval.")
            .AllowAnonymous()
            .Produces<AuthTokens>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .AddOpenApiOperationTransformer(AuthEndpoints.RetryAfterOn503Documented);

        const string UserCodeErrors = "400 auth.code_invalid: wrong, expired or already used code. 429 auth.too_many_attempts: "
            + "too many wrong codes. 403 auth.api_key_forbidden: called with an API key.";
        codes.MapPost("/lookup", LookupAsync)
            .WithName("lookupDeviceCode")
            .WithSummary("Show what a device says about itself and the address it started from, before approving it.")
            .WithDescription(UserCodeErrors)
            .RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .Produces<DeviceCodeLookup>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        codes.MapPost("/approve", ApproveAsync)
            .WithName("approveDeviceCode")
            .WithSummary("Approve a pending device code: the device signs in as the calling user with that user's role. "
                + "Approve only a sign-in started on your own device.")
            .WithDescription(UserCodeErrors)
            .RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        codes.MapPost("/deny", DenyAsync)
            .WithName("denyDeviceCode")
            .WithSummary("Deny a pending device code: the device gets auth.device_code_denied.")
            .WithDescription(UserCodeErrors)
            .RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    private static async Task<Results<Ok<DeviceCodeStarted>, ProblemHttpResult>> StartAsync(DeviceCodeStartRequest request, HttpContext context,
        DeviceCodeService service, SettingsLoadResult settings, CancellationToken cancellationToken)
    {
        var result = await service.StartAsync(request, context.Connection.RemoteIpAddress,
            VerificationUri(context.Request, settings.Settings?.Http.BaseUrl), cancellationToken);
        if (result.Error is { } error)
            return Problem(context, error);
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(result.Value);
    }

    private static async Task<Results<Ok<AuthTokens>, ProblemHttpResult>> TokenAsync(DeviceCodeTokenRequest request, HttpContext context,
        DeviceCodeService service, CancellationToken cancellationToken) =>
        AuthEndpoints.ToResult(context, await service.PollAsync(request.DeviceCode, context.Connection.RemoteIpAddress, cancellationToken));

    private static async Task<Results<Ok<DeviceCodeLookup>, ProblemHttpResult>> LookupAsync(UserCodeRequest request, ClaimsPrincipal user,
        HttpContext context, DeviceCodeService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await service.LookupAsync(userId, request.UserCode, context.Connection.RemoteIpAddress, cancellationToken);
        return result.Error is { } error ? Problem(context, error) : TypedResults.Ok(result.Value);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> ApproveAsync(UserCodeRequest request, ClaimsPrincipal user,
        HttpContext context, DeviceCodeService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var error = await service.ApproveAsync(userId, request.UserCode, context.Connection.RemoteIpAddress, cancellationToken);
        return error is null ? TypedResults.NoContent() : Problem(context, error);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DenyAsync(UserCodeRequest request, ClaimsPrincipal user,
        HttpContext context, DeviceCodeService service, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var error = await service.DenyAsync(userId, request.UserCode, context.Connection.RemoteIpAddress, cancellationToken);
        return error is null ? TypedResults.NoContent() : Problem(context, error);
    }

    /// <summary>
    /// <c>/#/link</c> of the WebUI: scheme and <c>Host</c> of the request, then <c>Http:BaseUrl</c> (a proxy may strip
    /// the prefix), else the request's path base.
    /// </summary>
    internal static string VerificationUri(HttpRequest request, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(request);
        var basePath = string.IsNullOrEmpty(baseUrl) ? request.PathBase.ToUriComponent() : baseUrl;
        return request.Scheme + "://" + request.Host.ToUriComponent() + basePath + DeviceCodeRules.VerificationPath;
    }

    private static ProblemHttpResult Problem(HttpContext context, DeviceCodeError error)
    {
        if (error.RetryAfter is { } wait)
            ApiProblem.SetRetryAfter(context.Response, wait);
        return ApiProblem.Create(error.Status, error.Code, error.Title);
    }
}
