using System.Security.Claims;
using Snugshelf.Core.Problems;
using Snugshelf.Import;
using Snugshelf.Import.Export;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Datenexport (IMPORT „Datei-Format“, DSGVO Art. 15, D96): <c>GET /users/me/export</c> für jeden angemeldeten User,
/// <c>GET /users/{id}/export</c> für Admins (Audit <c>UserDataExported</c>). Logik in <see cref="UserExporter"/>.
/// </summary>
public static class UserExportEndpoints
{
    public static RouteGroupBuilder MapUserExportEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/users/me/export", ExportMeAsync)
            .WithTags("Users")
            .WithName("exportMyData")
            .WithSummary("Export the own history (scope=history, default) or everything stored about the user (scope=full: devices, sessions, security audit, API keys without the key). Never paths, never other users.")
            .WithDescription("403 auth.api_key_forbidden: called with an API key.")
            .RequireAuthorization(SnugshelfAuth.InteractivePolicy)
            .Produces<UserExport>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        api.MapGet("/users/{id:guid}/export", ExportUserAsync)
            .WithTags("Users")
            .WithName("exportUserData")
            .WithSummary("Admin export of another user's data, also for disabled users. Writes the security audit entry UserDataExported.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .Produces<UserExport>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary>
    /// <c>scope</c> als Text (<c>history</c>, <c>full</c>, Groß-/Kleinschreibung egal): Die Bindung eines Enums im Query
    /// unterscheidet sie, das Schema nennt aber die camelCase-Werte. Sonst 400 <c>request.invalid</c>.
    /// </summary>
    private static UserExportScope? ParseScope(string? scope) =>
        string.IsNullOrEmpty(scope) ? UserExportScope.History
        : Enum.TryParse<UserExportScope>(scope, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !char.IsDigit(scope[0]) ? parsed
        : null;

    private static async Task<IResult> ExportMeAsync(string? scope, ClaimsPrincipal user, UserExporter exporter, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        if (ParseScope(scope) is not { } parsed)
            return BadScope();
        return await exporter.ExportAsync(userId, parsed, cancellationToken) is { } export
            ? TypedResults.Ok(export)
            : ApiProblem.NotSignedIn();
    }

    private static async Task<IResult> ExportUserAsync(
        Guid id, string? scope, ClaimsPrincipal user, HttpContext context, UserExporter exporter, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        if (ParseScope(scope) is not { } parsed)
            return BadScope();
        return await exporter.ExportForAdminAsync(id, parsed, actorId, context.Connection.RemoteIpAddress?.ToString(), cancellationToken)
            is { } export
            ? TypedResults.Ok(export)
            : ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.UserNotFound, "User not found.");
    }

    private static IResult BadScope() =>
        ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "scope is history or full.",
            text: ProblemText.Of("problems.request.invalid.export_scope"));
}
