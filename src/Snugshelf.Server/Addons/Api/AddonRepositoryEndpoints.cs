using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Addons.Api;

/// <summary>Body of <c>POST /addons/repositories</c>: the https URL of the index file.</summary>
public sealed record AddAddonRepositoryRequest(string? Url);

/// <summary>Body of <c>POST /addons/keys</c>: a base64 Ed25519 SubjectPublicKeyInfo, an optional name and the caller's password.</summary>
public sealed record TrustAddonKeyRequest(string? PublicKey, string? Name, string? Password);

/// <summary>
/// Admin API of the addon repositories and the trusted publisher keys (work package scope item 15), policy <c>admin</c>,
/// below <c>/api/v1/addons</c>. Trusting a key takes the caller's password (rate limit <c>auth</c>).
/// </summary>
public static class AddonRepositoryEndpoints
{
    public static RouteGroupBuilder MapAddonRepositoryEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var addons = api.MapGroup("/addons").WithTags("Addons").RequireAuthorization(SnugshelfAuth.AdminPolicy);

        addons.MapGet("/repositories", ListRepositoriesAsync)
            .WithName("listAddonRepositories")
            .WithSummary("The addon repositories the admins added, ordered by name.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        addons.MapPost("/repositories", AddRepositoryAsync)
            .WithName("addAddonRepository")
            .WithSummary("Add a repository by the https URL of its index file. The index is read live and validated; the answer offers " +
                "its publisher keys with fingerprints and whether each is trusted (adding never trusts a key). Writes the audit entry AddonRepositoryAdded.")
            .WithDescription("400 addon.url_not_allowed: not an https URL or a blocked address. 400 addon.repository_invalid: the index is not valid. " +
                "409 addon.repository_exists: the URL is added already. 502 addon.download_failed: the index could not be fetched.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        addons.MapDelete("/repositories/{id:guid}", RemoveRepositoryAsync)
            .WithName("removeAddonRepository")
            .WithSummary("Remove a repository. Update offers pointing to it and its notices are cleared; installed addons stay. " +
                "Writes the audit entry AddonRepositoryRemoved.")
            .WithDescription("404 addon.repository_not_found: no repository has this id.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        addons.MapGet("/repositories/{id:guid}/addons", RepositoryAddonsAsync)
            .WithName("listAddonRepositoryEntries")
            .WithSummary("The live entries of a repository's index with compatibility, the installed and pending version and the trust of the signing key.")
            .WithDescription("404 addon.repository_not_found: no repository has this id. 400 addon.repository_invalid: the index is no longer valid. " +
                "400 addon.url_not_allowed: the index address is blocked now. 502 addon.download_failed: the index could not be fetched.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        addons.MapGet("/keys", ListKeysAsync)
            .WithName("listAddonKeys")
            .WithSummary("The trusted publisher keys with fingerprint, name and when and by whom each was trusted.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        addons.MapPost("/keys", TrustKeyAsync)
            .WithName("trustAddonKey")
            .WithSummary("Trust a publisher key (base64 Ed25519 SubjectPublicKeyInfo), confirmed by the caller's password. Packages signed by it " +
                "install as signed. Writes the audit entry AddonPublisherTrusted.")
            .WithDescription("400 request.invalid: the password is missing. 400 addon.key_invalid: not an Ed25519 key, or the name is longer than " +
                "200 characters. 401 auth.token_revoked: the caller is no longer an active admin. 403 auth.invalid_credentials: the password is wrong. " +
                "409 addon.key_exists: the key is trusted already. 429 auth.too_many_attempts: too many wrong passwords.")
            .RequireRateLimiting(RateLimitPolicies.Auth)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        addons.MapDelete("/keys/{fingerprint}", UntrustKeyAsync)
            .WithName("untrustAddonKey")
            .WithSummary("End the trust in a publisher key. An installed addon signed by it waits for a confirmation at the next start. " +
                "Writes the audit entry AddonPublisherUntrusted.")
            .WithDescription("404 addon.key_not_found: no trusted key has this fingerprint.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Ok<IReadOnlyList<AddonRepositoryView>>> ListRepositoriesAsync(IAddonRepositoryService repositories,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await repositories.ListAsync(cancellationToken));

    private static async Task<Results<Created<AddonRepositoryAdded>, ProblemHttpResult>> AddRepositoryAsync(
        AddAddonRepositoryRequest request, ClaimsPrincipal user, HttpContext context, IAddonRepositoryService repositories,
        CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var added = await repositories.AddAsync(request.Url, actorId, context.Connection.RemoteIpAddress, cancellationToken);
        return added.Value is { } value
            ? TypedResults.Created($"addons/repositories/{value.Repository.Id:D}", value)
            : ApiProblem.From(added.Problem!);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> RemoveRepositoryAsync(
        Guid id, ClaimsPrincipal user, HttpContext context, IAddonRepositoryService repositories, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var removed = await repositories.RemoveAsync(id, actorId, context.Connection.RemoteIpAddress, cancellationToken);
        return removed.Succeeded ? TypedResults.NoContent() : ApiProblem.From(removed.Problem!);
    }

    private static async Task<Results<Ok<AddonRepositoryEntries>, ProblemHttpResult>> RepositoryAddonsAsync(
        Guid id, IAddonRepositoryService repositories, CancellationToken cancellationToken)
    {
        var entries = await repositories.EntriesAsync(id, cancellationToken);
        return entries.Value is { } value ? TypedResults.Ok(value) : ApiProblem.From(entries.Problem!);
    }

    private static async Task<Ok<IReadOnlyList<AddonPublisherKeyView>>> ListKeysAsync(IAddonPublisherKeyService keys, CancellationToken cancellationToken) =>
        TypedResults.Ok(await keys.ListAsync(cancellationToken));

    private static async Task<Results<Created<AddonPublisherKeyView>, ProblemHttpResult>> TrustKeyAsync(
        TrustAddonKeyRequest request, ClaimsPrincipal user, HttpContext context, IAddonPublisherKeyService keys,
        IDbContextFactory<SnugshelfDbContext> contexts, IFailedAttemptThrottle throttle, IPasswordHasher hasher, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        if (await AddonInstallEndpoints.ConfirmPasswordAsync(request.Password, actorId, context, contexts, throttle, hasher, cancellationToken) is { } refused)
            return refused;
        var trusted = await keys.TrustAsync(request.PublicKey, request.Name, actorId, context.Connection.RemoteIpAddress, cancellationToken);
        return trusted.Value is { } key
            ? TypedResults.Created($"addons/keys/{key.Fingerprint}", key)
            : ApiProblem.From(trusted.Problem!);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> UntrustKeyAsync(
        string fingerprint, ClaimsPrincipal user, HttpContext context, IAddonPublisherKeyService keys, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var removed = await keys.UntrustAsync(fingerprint, actorId, context.Connection.RemoteIpAddress, cancellationToken);
        return removed.Succeeded ? TypedResults.NoContent() : ApiProblem.From(removed.Problem!);
    }
}
