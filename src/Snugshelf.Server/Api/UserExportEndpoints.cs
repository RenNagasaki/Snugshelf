using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Import;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Datenexport (IMPORT „Datei-Format“, DSGVO Art. 15): <c>GET /users/me/export</c> für jeden angemeldeten User,
/// <c>GET /users/{id}/export</c> für Admins (Audit <c>UserDataExported</c>). Andockstelle M3.5 Welle 0, Umsetzung Plan
/// <c>m35-sources</c>, bis dahin 501.
/// </summary>
public static class UserExportEndpoints
{
    public static RouteGroupBuilder MapUserExportEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/users/me/export", NotYetMe)
            .WithTags("Users")
            .WithName("exportMyData")
            .WithSummary("Export the own history (scope=history, default) or everything stored about the user (scope=full: devices, sessions, security audit). Never paths, never other users.")
            .RequireAuthorization()
            .Produces<UserExport>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        api.MapGet("/users/{id:guid}/export", NotYetUser)
            .WithTags("Users")
            .WithName("exportUserData")
            .WithSummary("Admin export of another user's data, also for disabled users. Writes the security audit entry UserDataExported.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .Produces<UserExport>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static ProblemHttpResult NotYetMe(UserExportScope? scope) => ApiProblem.NotImplemented();

    private static ProblemHttpResult NotYetUser(Guid id, UserExportScope? scope) => ApiProblem.NotImplemented();
}
