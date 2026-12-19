using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Restart;

/// <summary><c>POST /api/v1/admin/restart</c> (ADDONS.md 10), policy <c>admin</c>, rate limit <c>auth</c>.</summary>
public static class RestartEndpoints
{
    public static IServiceCollection AddSnugshelfRestart(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IServerRestart, ServerRestartService>();
        return services;
    }

    public static RouteGroupBuilder MapRestartEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/admin/restart", RestartAsync)
            .WithTags("Admin")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .WithName("restartServer")
            .WithSummary("Restart the server: answers 202, then stops in order with exit code 0; the container's restart policy " +
                "(unless-stopped or always) starts it again. Needed after enabling or disabling an addon.")
            .WithDescription("403 auth.invalid_credentials: the password is wrong. 409 feature.unavailable: Server:AllowRestart is false. " +
                "409 server.busy: a backup job is running.")
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    private static async Task<Results<Accepted, ProblemHttpResult>> RestartAsync(
        RestartRequest request, ClaimsPrincipal user, HttpContext context, IServerRestart restart, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var outcome = await restart.RequestAsync(actorId, request.Password, context.Connection.RemoteIpAddress, cancellationToken);
        if (outcome.Accepted)
        {
            // Stop only after the 202 was sent, so the client gets the answer before the server goes down.
            context.Response.OnCompleted(() =>
            {
                restart.Stop();
                return Task.CompletedTask;
            });
            return TypedResults.Accepted((string?)null);
        }
        return outcome.RetryAfter is { } wait
            ? ThrottledProblem.Create(context, wait)
            : ApiProblem.Create(outcome.Status, outcome.Code!, outcome.Title!);
    }
}
