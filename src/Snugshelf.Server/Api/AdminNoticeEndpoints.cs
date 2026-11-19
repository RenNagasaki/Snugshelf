using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Notices;
using Snugshelf.Data.Notices;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /api/v1/admin/notices</c> und <c>POST /api/v1/admin/notices/{id}/ack</c> (ARCHITECTURE §7), nur Admins.</summary>
public static class AdminNoticeEndpoints
{
    public const string NotFoundCode = "notice.not_found";

    public static RouteGroupBuilder MapAdminNoticeEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var notices = api.MapGroup("/admin/notices").WithTags("Admin").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        notices.MapGet("/", ListAsync)
            .WithName("listAdminNotices")
            .WithSummary("Admin notices, open ones first. Acknowledged ones only with includeAcknowledged=true.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        notices.MapPost("/{id:guid}/ack", AcknowledgeAsync)
            .WithName("acknowledgeAdminNotice")
            .WithSummary("Acknowledge a notice. It reopens when it occurs again.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }

    private static async Task<Ok<IReadOnlyList<AdminNoticeView>>> ListAsync(
        AdminNoticeService notices, CancellationToken cancellationToken, bool includeAcknowledged = false) =>
        TypedResults.Ok(await notices.ListAsync(includeAcknowledged, cancellationToken));

    private static async Task<Results<Ok<AdminNoticeView>, ProblemHttpResult>> AcknowledgeAsync(
        Guid id, ClaimsPrincipal user, AdminNoticeService notices, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.");
        var notice = await notices.AcknowledgeAsync(id, userId, cancellationToken);
        return notice is null
            ? ApiProblem.Create(StatusCodes.Status404NotFound, NotFoundCode, "Notice not found.")
            : TypedResults.Ok(notice);
    }
}
