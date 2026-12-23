using Microsoft.AspNetCore.RateLimiting;
using Snugshelf.Core.Problems;

namespace Snugshelf.Server.Http;

/// <summary>
/// Applies the policy an endpoint names with <c>RequireRateLimiting</c> (the framework's
/// <see cref="EnableRateLimitingAttribute"/>; the most specific one wins, so an endpoint's own policy beats its
/// group's). Used instead of the framework middleware, whose internal limiter outlives the host (<see cref="SnugshelfRateLimiter"/>).
/// </summary>
public sealed class SnugshelfRateLimitingMiddleware(RequestDelegate next, SnugshelfRateLimiter limiter)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var metadata = context.GetEndpoint()?.Metadata;
        var enable = metadata?.GetMetadata<EnableRateLimitingAttribute>();
        if (enable is null || metadata!.GetMetadata<DisableRateLimitingAttribute>() is not null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        // Fail closed: a policy object instead of a name would otherwise let every request through.
        var policy = enable.PolicyName
            ?? throw new InvalidOperationException("Rate-limit policies must be named (RateLimitPolicies); policy objects are not supported.");
        using var lease = limiter.TryAcquire(context, policy);
        if (lease is null)
        {
            ProblemLanguage.UseHeaderOnly(context);
            await ApiProblem.WriteAsync(context, StatusCodes.Status503ServiceUnavailable, ProblemCodes.Unavailable, "The server is shutting down.",
                text: ProblemText.Of("problems.server.unavailable.shutting_down")).ConfigureAwait(false);
            return;
        }
        if (!lease.IsAcquired)
        {
            await SnugshelfRateLimiting.RejectAsync(context, lease).ConfigureAwait(false);
            return;
        }
        await next(context).ConfigureAwait(false);
    }
}

public static class SnugshelfRateLimitingMiddlewareExtensions
{
    /// <summary>After <c>UseAuthentication</c> (policies count per user) and after <c>UseRouting</c> (endpoint metadata).</summary>
    public static IApplicationBuilder UseSnugshelfRateLimiting(this IApplicationBuilder app) =>
        app.UseMiddleware<SnugshelfRateLimitingMiddleware>();
}
