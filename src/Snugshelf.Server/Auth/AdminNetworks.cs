using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Auth;

/// <summary>Teil der Policy <c>admin</c>: die Client-Adresse liegt in <c>Admin:AllowedNetworks</c> (§11), ohne Liste immer.</summary>
public sealed class AdminNetworkRequirement : IAuthorizationRequirement;

public sealed class AdminNetworkHandler(NetworkPolicy networks) : AuthorizationHandler<AdminNetworkRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminNetworkRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        var address = (context.Resource as HttpContext)?.Connection.RemoteIpAddress;
        if (networks.IsAdminAllowed(address))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>Policy <c>interactive</c> (D138): fails for a principal authenticated with an API key.</summary>
public sealed class InteractiveRequirement : IAuthorizationRequirement;

public sealed class InteractiveHandler : AuthorizationHandler<InteractiveRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, InteractiveRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.User.Identity?.IsAuthenticated == true && !SnugshelfClaims.IsApiKey(context.User))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 401 und 403 als problem+json. Scheitert die Policy am Netz, trägt die 403 <c>auth.admin_network_denied</c>, damit
/// der Admin weiß, dass nicht seine Rolle fehlt.
/// </summary>
public sealed class SnugshelfAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<AdminNetworkRequirement>().Any() == true)
        {
            ProblemLanguage.UseHeaderOnly(context);
            await ApiProblem.WriteAsync(context, StatusCodes.Status403Forbidden, ProblemCodes.AdminNetworkDenied,
                "Admin functions are not available from this network.").ConfigureAwait(false);
            return;
        }
        if (authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<InteractiveRequirement>().Any() == true)
        {
            await ApiProblem.WriteAsync(context, StatusCodes.Status403Forbidden, ProblemCodes.ApiKeyForbidden,
                "Not available with an API key.").ConfigureAwait(false);
            return;
        }
        await _default.HandleAsync(next, context, policy, authorizeResult).ConfigureAwait(false);
    }
}
