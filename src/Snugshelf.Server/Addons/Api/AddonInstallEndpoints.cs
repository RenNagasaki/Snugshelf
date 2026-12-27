using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Addons.DataDeletion;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Api;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Addons.Api;

/// <summary>
/// Body of <c>POST /addons/install/inspect</c>: either <see cref="Url"/> with <see cref="Sha256"/>, or
/// <see cref="RepositoryId"/>, <see cref="AddonId"/> and <see cref="Version"/> of a repository entry.
/// </summary>
public sealed record InspectAddonRequest(string? Url, string? Sha256, Guid? RepositoryId, string? AddonId, string? Version);

/// <summary>Body of <c>POST /addons/install</c>: the inspection token, the confirmation of an unsigned package and the caller's password.</summary>
public sealed record InstallAddonRequest(string? Token, bool? ConfirmUnsigned, string? Password);

/// <summary>Body of the addon actions that only need the caller's password (<c>confirm</c>, <c>delete-data</c>).</summary>
public sealed record AddonPasswordRequest(string? Password);

/// <summary>
/// Install, update, confirm, remove, delete data and update check of the addons (work package scope items 5, 11, 12,
/// 13 and 15), mapped into the <c>/addons</c> group of <see cref="AddonAdminEndpoints"/>. Commit, confirm and delete data
/// take the caller's password (rate limit <c>auth</c>); an update is an inspection and needs it at the commit.
/// </summary>
public static class AddonInstallEndpoints
{
    private const string PasswordProblems = "400 request.invalid: the password is missing. 401 auth.token_revoked: the caller is no longer an active admin. " +
        "403 auth.invalid_credentials: the password is wrong. 429 auth.too_many_attempts: too many wrong passwords.";

    private const string InspectionProblems = "400 addon.hash_mismatch, addon.package_invalid (reason in detail; for a repository " +
        "entry also when the package names another id or version), addon.incompatible (reason in detail), " +
        "addon.signature_invalid, addon.id_reserved, addon.url_not_allowed. 409 addon.version_not_newer, addon.remove_pending. " +
        "413 addon.package_too_large. 502 addon.download_failed.";

    internal static void Map(RouteGroupBuilder addons)
    {
        addons.MapPost("/install/inspect", InspectAsync)
            .WithName("inspectAddonPackage")
            .WithSummary("Fetch an addon package from an https URL (with its SHA-256) or from a repository entry, check it and stage it for " +
                "30 minutes. Nothing is installed: the answer shows id, version, publisher, license, source, trust and contributions and " +
                "carries the token POST /addons/install commits. Large packages are fetched within this request.")
            .WithDescription("400 request.invalid: neither or both forms, or sha256 is not 64 hexadecimal characters. " +
                "404 addon.repository_not_found: no repository has this id. 404 addon.not_found: the repository does not list this entry. " +
                "400 addon.repository_invalid: the repository index is no longer valid. " + InspectionProblems)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        addons.MapPost("/install", InstallAsync)
            .WithName("installAddon")
            .WithSummary("Install the inspected package, confirmed by the caller's password. A new or reinstalled addon gets the status " +
                "installed, a newer version becomes the pending version; both take effect at the next start. An unsigned package needs " +
                "confirmUnsigned. Writes the audit entry AddonInstalled or AddonUpdated.")
            .WithDescription("400 request.invalid: the token is missing. 400 addon.unsigned_needs_confirmation: unsigned without confirmUnsigned. " +
                "400 addon.hash_mismatch: the staged files changed. 400 addon.signature_invalid. 404 addon.inspection_not_found: the token is " +
                "unknown or expired. 409 addon.version_not_newer, addon.remove_pending. 409 addon.busy: another change to this addon is running. " +
                "409 server.busy: a backup is running. " + PasswordProblems)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        addons.MapPost("/update-check", UpdateCheckAsync)
            .WithName("checkAddonUpdates")
            .WithSummary("Queue the job addon-update-check, which reads every repository and records the newest compatible version per addon. " +
                "A job queued already is returned instead of a second one.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        addons.MapPost("/{id}/update", UpdateAsync)
            .WithName("inspectAddonUpdate")
            .WithSummary("Fetch and inspect the update the update check found for this addon (its update field), like POST /addons/install/inspect. " +
                "Commit the answer with POST /addons/install.")
            .WithDescription("404 addon.not_found: no addon with this id is installed. 409 addon.no_update: no update was found or the repository " +
                "no longer lists it. 400 addon.repository_invalid: the repository index is no longer valid. " + InspectionProblems)
            .WithOrder(AddonAdminEndpoints.BeforeAddonEndpoints)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        addons.MapPost("/{id}/confirm", ConfirmAsync)
            .WithName("confirmAddon")
            .WithSummary("Confirm the waiting installed and/or pending version of an addon as unsigned, with the caller's password. The installed " +
                "version (status awaitingConfirmation) loads at the next start. Writes the audit entry AddonUnsignedConfirmed.")
            .WithDescription("404 addon.not_found: no addon with this id is installed. 409 addon.first_party: a first-party addon " +
                "(snugshelf.*) is never confirmed (checked before the password). 409 addon.not_awaiting_confirmation: nothing waits. " +
                "409 addon.busy: another change to this addon is running. " + PasswordProblems)
            .WithOrder(AddonAdminEndpoints.BeforeAddonEndpoints)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        addons.MapDelete("/{id}", RemoveAsync)
            .WithName("removeAddon")
            .WithSummary("Remove an addon at the next start; a pending version is dropped. Its data stays until POST /addons/{id}/delete-data. " +
                "Writes the audit entry AddonRemoved.")
            .WithDescription("404 addon.not_found: no addon with this id is installed. 409 addon.first_party: a first-party addon " +
                "(snugshelf.*) can be disabled but not removed. 409 addon.remove_pending: the removal is pending already. " +
                "409 addon.busy: another change to this addon is running.")
            .WithOrder(AddonAdminEndpoints.BeforeAddonEndpoints)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        addons.MapDelete("/{id}/removal", UndoRemovalAsync)
            .WithName("undoAddonRemoval")
            .WithSummary("Undo a pending removal before the restart.")
            .WithDescription("404 addon.not_found: no addon with this id is installed. 409 addon.first_party: a first-party addon " +
                "(snugshelf.*) is never removed. 409 addon.not_remove_pending: no removal is pending. " +
                "409 addon.busy: another change to this addon is running.")
            .WithOrder(AddonAdminEndpoints.BeforeAddonEndpoints)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        addons.MapPost("/{id}/delete-data", DeleteDataAsync)
            .WithName("deleteAddonData")
            .WithSummary("Queue the job addon-delete-data for a removed addon, confirmed by the caller's password: it deletes the addon's services, " +
                "feeds, notifications, themes, notices, store rows and its state row; archived import sources and the security audit stay. " +
                "Writes the audit entry AddonDataDeleted when the job runs. A job queued already for this addon is returned.")
            .WithDescription("404 addon.not_found: no addon with this id is installed. 409 addon.first_party: a first-party addon " +
                "(snugshelf.*) the server image still ships, or names in an invalid bundled package (checked before the password). " +
                "409 addon.not_removed: the status is not missing or the " +
                "folder exists (a retired first-party addon, which the image no longer ships, passes with its folder). 409 addon.data_in_use: libraries of its library types or import sources of it exist (counts in detail). " +
                "409 addon.busy: another change to this addon is running. " + PasswordProblems)
            .WithOrder(AddonAdminEndpoints.BeforeAddonEndpoints)
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    private static async Task<Results<Ok<AddonInspection>, ProblemHttpResult>> InspectAsync(
        InspectAddonRequest request, IAddonInstaller installer, IAddonDownloader downloader, IAddonRepositoryService repositories,
        IDbContextFactory<SnugshelfDbContext> contexts, CancellationToken cancellationToken)
    {
        var urlForm = request.Url is not null || request.Sha256 is not null;
        var repositoryForm = request.RepositoryId is not null || request.AddonId is not null || request.Version is not null;
        if (urlForm == repositoryForm || (urlForm && (request.Url is null || request.Sha256 is null))
            || (repositoryForm && (request.RepositoryId is null || request.AddonId is null || request.Version is null)))
        {
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest,
                "Give either url and sha256, or repositoryId, addonId and version.", ProblemText.Of("problems.request.invalid.addon_inspect_source"));
        }

        if (urlForm)
        {
            if (!IsSha256(request.Sha256!))
                return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "sha256 must be 64 hexadecimal characters.",
                    ProblemText.Of("problems.request.invalid.addon_sha256"));
            return await DownloadAndInspectAsync(installer, downloader, request.Url!, AddonDownloadTarget.AdminEntered,
                new AddonInspectRequest(request.Sha256, AddonPackageSource.Url, request.Url!), cancellationToken);
        }

        var resolved = await repositories.ResolveEntryAsync(request.RepositoryId!.Value, request.AddonId!, request.Version!, cancellationToken);
        if (resolved.Problem is { } refused)
            return ApiProblem.From(refused);
        return await InspectEntryAsync(installer, downloader, contexts, resolved.Value!, cancellationToken);
    }

    private static async Task<Results<Ok<AddonInspection>, ProblemHttpResult>> UpdateAsync(
        string id, IAddonInstaller installer, IAddonDownloader downloader, IAddonUpdateService updates,
        IDbContextFactory<SnugshelfDbContext> contexts, CancellationToken cancellationToken)
    {
        var resolved = await updates.ResolveAsync(id, cancellationToken);
        if (resolved.Problem is { } refused)
            return refused.Code == AddonErrors.NotFound ? NotFound(id) : ApiProblem.From(refused);
        return await InspectEntryAsync(installer, downloader, contexts, resolved.Value!, cancellationToken);
    }

    private static async Task<Results<Ok<AddonInspection>, ProblemHttpResult>> InspectEntryAsync(IAddonInstaller installer,
        IAddonDownloader downloader, IDbContextFactory<SnugshelfDbContext> contexts, AddonRepositoryPackage entry, CancellationToken cancellationToken)
    {
        string label;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            label = await db.AddonRepositories.AsNoTracking().Where(r => r.Id == entry.RepositoryId).Select(r => r.Name)
                .SingleOrDefaultAsync(cancellationToken) ?? entry.Url;
        }
        return await DownloadAndInspectAsync(installer, downloader, entry.Url, entry.Target,
            new AddonInspectRequest(entry.Sha256, AddonPackageSource.Repository, label, (entry.AddonId, entry.Version)), cancellationToken);
    }

    private static async Task<Results<Ok<AddonInspection>, ProblemHttpResult>> DownloadAndInspectAsync(IAddonInstaller installer,
        IAddonDownloader downloader, string url, AddonDownloadTarget target, AddonInspectRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await using var download = await downloader.OpenPackageAsync(url, target, cancellationToken);
            var inspected = await installer.InspectAsync(download.Content, request, cancellationToken);
            return inspected.Value is { } inspection ? TypedResults.Ok(inspection) : ApiProblem.From(inspected.Problem!);
        }
        catch (AddonDownloadException failed)
        {
            return ApiProblem.From(failed);
        }
    }

    private static async Task<Results<Ok<AddonCommitted>, ProblemHttpResult>> InstallAsync(
        InstallAddonRequest request, ClaimsPrincipal user, HttpContext context, IAddonInstaller installer,
        IDbContextFactory<SnugshelfDbContext> contexts, IFailedAttemptThrottle throttle, IPasswordHasher hasher, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        if (string.IsNullOrEmpty(request.Token))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "token is required.",
                ProblemText.Of("problems.request.invalid.addon_token_required"));
        if (await ConfirmPasswordAsync(request.Password, actorId, context, contexts, throttle, hasher, cancellationToken) is { } refused)
            return refused;
        var committed = await installer.CommitAsync(request.Token, request.ConfirmUnsigned ?? false, actorId, cancellationToken);
        return committed.Value is { } value ? TypedResults.Ok(value) : ApiProblem.From(committed.Problem!);
    }

    private static async Task<Results<Ok<AddonConfirmed>, ProblemHttpResult>> ConfirmAsync(
        string id, AddonPasswordRequest request, ClaimsPrincipal user, HttpContext context, IAddonInstaller installer, IAddonAdminService admin,
        IDbContextFactory<SnugshelfDbContext> contexts, IFailedAttemptThrottle throttle, IPasswordHasher hasher, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        if (await admin.FirstPartyRefusalAsync(id, FirstPartyAction.Confirm, cancellationToken) is { } firstParty)
            return Problem(firstParty, id);
        if (await ConfirmPasswordAsync(request.Password, actorId, context, contexts, throttle, hasher, cancellationToken) is { } refused)
            return refused;
        var confirmed = await installer.ConfirmAsync(id, actorId, cancellationToken);
        return confirmed.Value is { } value ? TypedResults.Ok(value) : Problem(confirmed.Problem!, id);
    }

    private static async Task<Results<Ok<AddonView>, ProblemHttpResult>> RemoveAsync(
        string id, ClaimsPrincipal user, HttpContext context, IAddonAdminService admin, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var removed = await admin.RemoveAsync(id, actorId, context.Connection.RemoteIpAddress, cancellationToken);
        return removed.Value is { } view ? TypedResults.Ok(view) : Problem(removed.Problem!, id);
    }

    private static async Task<Results<Ok<AddonView>, ProblemHttpResult>> UndoRemovalAsync(string id, IAddonAdminService admin,
        CancellationToken cancellationToken)
    {
        var undone = await admin.UndoRemovalAsync(id, cancellationToken);
        return undone.Value is { } view ? TypedResults.Ok(view) : Problem(undone.Problem!, id);
    }

    private static async Task<Results<Accepted<JobAccepted>, ProblemHttpResult>> DeleteDataAsync(
        string id, AddonPasswordRequest request, ClaimsPrincipal user, HttpContext context, IAddonDataDeletion deletion, IAddonAdminService admin,
        IJobLock locks, IJobScheduler scheduler, IDbContextFactory<SnugshelfDbContext> contexts, IFailedAttemptThrottle throttle,
        IPasswordHasher hasher, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        if (await admin.FirstPartyRefusalAsync(id, FirstPartyAction.DeleteData, cancellationToken) is { } firstParty)
            return Problem(firstParty, id);
        if (await ConfirmPasswordAsync(request.Password, actorId, context, contexts, throttle, hasher, cancellationToken) is { } refused)
            return refused;
        var checkedTarget = await deletion.CheckAsync(id, cancellationToken);
        if (checkedTarget.Value is not { } target)
            return Problem(checkedTarget.Problem!, id);
        await using (var probe = await locks.TryAcquireAsync(JobLockKeys.AddonInstall(target.AddonId), cancellationToken))
        {
            if (probe is null)
                return Problem(new AddonProblem(StatusCodes.Status409Conflict, AddonInstallErrors.Busy,
                    $"Another change to the addon {target.AddonId} is running."), id);
        }
        var job = await scheduler.EnqueueAsync(target.JobRequest(actorId), cancellationToken);
        return TypedResults.Accepted($"jobs/{job.JobId}", new JobAccepted(job.JobId));
    }

    private static async Task<Accepted<JobAccepted>> UpdateCheckAsync(IJobScheduler scheduler, CancellationToken cancellationToken)
    {
        var job = await scheduler.EnqueueAsync(new JobRequest(JobKinds.AddonUpdateCheck), cancellationToken);
        return TypedResults.Accepted($"jobs/{job.JobId}", new JobAccepted(job.JobId));
    }

    /// <summary>
    /// The password rule of scope item 15 through <see cref="AdminConfirmation.ConfirmAsync"/>: null when confirmed, else
    /// 400 (missing), 401, 403 or 429.
    /// </summary>
    internal static async Task<ProblemHttpResult?> ConfirmPasswordAsync(string? password, Guid actorId, HttpContext context,
        IDbContextFactory<SnugshelfDbContext> contexts, IFailedAttemptThrottle throttle, IPasswordHasher hasher, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(password) || password.Length > AccountRules.MaxPasswordLength)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The password is required.",
                ProblemText.Of("problems.request.invalid.addon_password_required"));
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        if (await AdminConfirmation.ConfirmAsync(db, throttle, hasher, actorId, password, context.Connection.RemoteIpAddress, cancellationToken) is not { } refused)
            return null;
        return refused.RetryAfter is { } wait ? ThrottledProblem.Create(context, wait) : ApiProblem.From(refused);
    }

    /// <summary>The problem of an addon action with the extension <c>addonId</c> (D173).</summary>
    internal static ProblemHttpResult Problem(IProblemOutcome problem, string addonId) =>
        ApiProblem.Create(problem.Status, problem.Code ?? ProblemCodes.ForStatus(problem.Status), problem.Message ?? "The addon action was refused.",
            problem.Text ?? ProblemText.Of("problems." + problem.Code), extensions: AddonErrors.Concerning(addonId));

    private static ProblemHttpResult NotFound(string addonId) =>
        Problem(new AddonProblem(StatusCodes.Status404NotFound, AddonErrors.NotFound, "No such addon.", ProblemText.Of("problems.addon.not_found")), addonId);

    private static bool IsSha256(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
}
