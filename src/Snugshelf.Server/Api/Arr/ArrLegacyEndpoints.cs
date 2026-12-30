using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api.Arr;

/// <summary>
/// The operations below <c>/integrations/arr</c> (admins only) and the webhook <c>POST /hooks/arr/{instanceId}</c>, answered by
/// the addon <c>snugshelf.arr</c>. Without it they answer 404 <c>addon.not_found</c>; the webhook checks secret and payload
/// first, so a wrong secret is 401 in every state.
/// </summary>
public sealed class ArrLegacyEndpoints : ILegacyEndpoints
{
    /// <summary>The largest accepted webhook payload. A season pack with every field stays far below.</summary>
    public const int MaxWebhookBytes = 1024 * 1024;

    private const string Owner = "snugshelf.arr";

    private const string ListArrInstances = "listArrInstances";
    private const string GetArrInstance = "getArrInstance";
    private const string CreateArrInstance = "createArrInstance";
    private const string UpdateArrInstance = "updateArrInstance";
    private const string DeleteArrInstance = "deleteArrInstance";
    private const string TestArrInstance = "testArrInstance";
    private const string RenewArrWebhookSecret = "renewArrWebhookSecret";
    private const string ListArrLibraryCoverage = "listArrLibraryCoverage";
    private const string CreateArrRequestTarget = "createArrRequestTarget";
    private const string UpdateArrRequestTarget = "updateArrRequestTarget";
    private const string DeleteArrRequestTarget = "deleteArrRequestTarget";
    private const string ArrWebhook = "arrWebhook";

    private const string AddonOff = "404 addon.not_found while the addon snugshelf.arr is not loaded.";

    public string AddonId => Owner;

    public IReadOnlyList<LegacyOperation> Operations { get; } =
    [
        new(ListArrInstances),
        new(GetArrInstance),
        new(CreateArrInstance),
        new(UpdateArrInstance),
        new(DeleteArrInstance),
        new(TestArrInstance),
        new(RenewArrWebhookSecret),
        new(ListArrLibraryCoverage),
        new(CreateArrRequestTarget),
        new(UpdateArrRequestTarget),
        new(DeleteArrRequestTarget),
        new(ArrWebhook),
    ];

    public void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var arr = api.MapGroup("/integrations/arr").WithTags("Integrations")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        arr.MapGet("/", ListAsync)
            .WithName(ListArrInstances)
            .WithSummary("Sonarr/Radarr instances. The API key never leaves the server, the webhook secret only on creation or renewal.")
            .WithDescription(AddonOff)
            .Produces<IReadOnlyList<ArrInstanceView>>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        arr.MapGet("/{id:guid}", GetAsync)
            .WithName(GetArrInstance)
            .WithDescription("404 arr.not_found. " + AddonOff)
            .Produces<ArrInstanceView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        arr.MapPost("/", CreateAsync)
            .WithName(CreateArrInstance)
            .WithSummary("Add a Sonarr/Radarr instance. The answer carries the webhook secret once (password of the *arr webhook connection).")
            .WithDescription("400 arr.kind_invalid, arr.name_invalid, arr.url_invalid, arr.api_key_required, arr.path_mapping_invalid. " + AddonOff)
            .Produces<ArrInstanceCreated>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        arr.MapPut("/{id:guid}", UpdateAsync)
            .WithName(UpdateArrInstance)
            .WithSummary("Change an instance. An empty apiKey keeps the stored one, pathMappings is the complete new list, kind is fixed.")
            .WithDescription("Errors as for create, plus 404 arr.not_found. A change of baseUrl, pathMappings or removeEntryAfterDelete is an ownership change (D145): 409 cleanup.run_in_progress while a cleanup run holds its lock, or 409 with the code of a module that refuses it. 409 item.conflict when other changes of the instance keep coming in between. " + AddonOff)
            .Produces<ArrInstanceView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        arr.MapDelete("/{id:guid}", DeleteAsync)
            .WithName(DeleteArrInstance)
            .WithSummary("Remove an instance.")
            .WithDescription("Its request targets go with it. 409 arr.unmonitor_pending while items deleted through it still have to be unmonitored, 409 cleanup.run_in_progress while a cleanup run holds its lock, 409 arr.instance_busy while a deletion through it is executing. 404 arr.not_found. " + AddonOff)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        arr.MapPost("/{id:guid}/test", TestAsync)
            .WithName(TestArrInstance)
            .WithSummary("Connection test: version, kind, root folders with their mapped Snugshelf path, quality profiles, tags and the ownership summary (entries, entries under a library folder of the kind, entries without a fitting mapping).")
            .WithDescription("Problems of the instance come back as success=false with code arr.unreachable, arr.unauthorized, arr.bad_response, arr.kind_mismatch or arr.api_key_unreadable. 404 arr.not_found. " + AddonOff)
            .Produces<ArrTestResult>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        arr.MapPost("/{id:guid}/webhook-secret", RenewSecretAsync)
            .WithName(RenewArrWebhookSecret)
            .WithSummary("Create a new webhook secret. The old one stops working at once.")
            .WithDescription("404 arr.not_found. 409 item.conflict when other changes of the instance keep coming in between. " + AddonOff)
            .Produces<ArrWebhookSecret>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        arr.MapGet("/libraries", ListLibraryCoverageAsync)
            .WithName(ListArrLibraryCoverage)
            .WithSummary("Per library with an *arr kind: the instances whose mapped root folders lie under or contain one of its folders (D145). A library without any is not *arr-managed.")
            .WithDescription("complete=false when an instance of the kind did not answer (its coverage is then unknown). Clips libraries have kind null and no instances. " + AddonOff)
            .Produces<IReadOnlyList<ArrLibraryCoverageView>>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        arr.MapPost("/{id:guid}/targets", CreateTargetAsync)
            .WithName(CreateArrRequestTarget)
            .WithSummary("Add a request target (quality profile, root folder, tags, standard or 4K) to an instance (D145).")
            .WithDescription("The profile, root folder and tags (the anime ones too) are checked live against the instance. Omitted values: minimumAvailability released, seriesType standard, seasonFolders and searchOnAdd true, tagRequestsWithUser false (true: requests sent through this target get the tag snugshelf-<user>-<id> of the requesting user, D146). A new default replaces the previous default of the same kind and quality. 400 arr.target_name_invalid, arr.target_name_taken, arr.target_profile_invalid, arr.target_root_invalid, arr.target_tag_invalid, arr.target_field_invalid (a field of the other kind); 404 arr.not_found; 409 arr.target_conflict; 502 arr.unreachable, arr.unauthorized, arr.bad_response, arr.api_key_unreadable. A root folder outside all library folders of the kind is accepted with the warning arr.target_root_outside_libraries. " + AddonOff)
            .Produces<ArrRequestTargetView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        arr.MapPut("/targets/{targetId:guid}", UpdateTargetAsync)
            .WithName(UpdateArrRequestTarget)
            .WithSummary("Change a request target. version is required.")
            .WithDescription("The body is the complete target, checked as for create. 404 arr.target_not_found, 409 item.conflict for a stale version, other errors as for create. " + AddonOff)
            .Produces<ArrRequestTargetView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status502BadGateway);
        arr.MapDelete("/targets/{targetId:guid}", DeleteTargetAsync)
            .WithName(DeleteArrRequestTarget)
            .WithSummary("Remove a request target.")
            .WithDescription("404 arr.target_not_found. " + AddonOff)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("/hooks/arr/{instanceId:guid}", WebhookAsync)
            .WithTags("Integrations")
            .WithName(ArrWebhook)
            .WithSummary("Webhook of the Sonarr/Radarr webhook connection (On Grab, On Import, On Rename, On Delete incl. file deletes, On Movie Added / On Series Add). HTTP Basic: any user name, the webhook secret as password.")
            .WithDescription("Queues a partial scan of the affected folders, debounced per folder (30 s). Grab and Download events also trigger the request sync; add, download and delete events trigger the library sync (D148). Paths outside the folders of every library of the instance's kind are ignored. 401 arr.webhook_unauthorized, 400 arr.webhook_payload_invalid, 429 auth.too_many_attempts. With the right secret " + AddonOff)
            .Accepts<JsonElement>("application/json")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Hooks)
            .Produces<ArrWebhookOutcome>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    private static Task<IResult> ListAsync(HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, ListArrInstances);

    private static Task<IResult> GetAsync(Guid id, HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, GetArrInstance);

    private static Task<IResult> CreateAsync(ArrInstanceInput input, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, CreateArrInstance, input);

    private static Task<IResult> UpdateAsync(Guid id, ArrInstanceInput input, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, UpdateArrInstance, input);

    private static Task<IResult> DeleteAsync(Guid id, HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, DeleteArrInstance);

    private static Task<IResult> TestAsync(Guid id, HttpContext context, ILegacyDispatcher addon) => addon.DispatchAsync(context, TestArrInstance);

    private static Task<IResult> RenewSecretAsync(Guid id, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, RenewArrWebhookSecret);

    private static Task<IResult> ListLibraryCoverageAsync(HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, ListArrLibraryCoverage);

    private static Task<IResult> CreateTargetAsync(Guid id, ArrRequestTargetInput input, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, CreateArrRequestTarget, input);

    private static Task<IResult> UpdateTargetAsync(Guid targetId, ArrRequestTargetInput input, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, UpdateArrRequestTarget, input);

    private static Task<IResult> DeleteTargetAsync(Guid targetId, HttpContext context, ILegacyDispatcher addon) =>
        addon.DispatchAsync(context, DeleteArrRequestTarget);

    /// <summary>
    /// Throttled like every password check: ask <see cref="IFailedAttemptThrottle"/> first, then check. An unknown instance, one
    /// of another addon and a wrong secret are the same answer. The payload is read only after the check.
    /// </summary>
    private static async Task<IResult> WebhookAsync(
        Guid instanceId,
        HttpContext context,
        IDbContextFactory<SnugshelfDbContext> contexts,
        IFailedAttemptThrottle throttle,
        ILegacyDispatcher addon,
        CancellationToken cancellationToken)
    {
        var key = "arr-hook|" + FailedAttemptKeys.Address(context.Connection.RemoteIpAddress);
        if (throttle.RetryAfter(key) is { } wait)
            return ThrottledProblem.Create(context, wait);
        var secret = AddonWebhookEndpoints.BasicPassword(context.Request.Headers.Authorization.ToString());
        string? hash;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            hash = await db.ExternalServices.AsNoTracking().Where(s => s.Id == instanceId && s.AddonId == Owner)
                .Select(s => s.WebhookSecretHash).SingleOrDefaultAsync(cancellationToken);
        }
        if (!ServiceWebhookSecrets.Matches(hash, secret))
        {
            throttle.RecordFailure(key);
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"snugshelf\", charset=\"UTF-8\"";
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, ArrProblemCodes.WebhookUnauthorized, "Missing or wrong webhook secret.");
        }
        throttle.RecordSuccess(key);

        if (await LimitedBody.ReadAsync(context.Request, MaxWebhookBytes, cancellationToken) is not { } body)
        {
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ArrProblemCodes.WebhookPayloadInvalid, "The payload is too large.",
                text: ProblemText.Of(ArrProblemCodes.WebhookTooLargeText, ("megabytes", MaxWebhookBytes / (1024 * 1024))));
        }
        JsonElement payload;
        try
        {
            // From a stream, because only that overload skips a byte order mark.
            using var stream = new MemoryStream(body);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            payload = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ArrProblemCodes.WebhookPayloadInvalid, "The payload is not JSON.",
                text: ProblemText.Of(ArrProblemCodes.WebhookNotJsonText));
        }
        return await addon.DispatchAsync(context, ArrWebhook, payload);
    }
}
