using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Integrations.Arr;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// *arr-Instanzen unter <c>/integrations/arr</c> (ARCHITECTURE §7 „Integrationen“, nur Admins) und der Webhook
/// <c>POST /hooks/arr/{instanceId}</c> (§5, Plan <c>m1-arr</c>). Logik in <c>Snugshelf.Integrations.Arr</c>.
/// </summary>
public static class ArrEndpoints
{
    /// <summary>Größter angenommener Webhook-Payload. Ein Staffelpaket mit allen Feldern bleibt weit darunter.</summary>
    public const int MaxWebhookBytes = 1024 * 1024;

    public const string WebhookPayloadInvalidCode = "arr.webhook_payload_invalid";

    public const string WebhookUnauthorizedCode = "arr.webhook_unauthorized";

    public static RouteGroupBuilder MapArrEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var arr = api.MapGroup("/integrations/arr").WithTags("Integrations")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        arr.MapGet("/", ListAsync)
            .WithName("listArrInstances")
            .WithSummary("Sonarr/Radarr instances. The API key never leaves the server, the webhook secret only on creation or renewal.");
        arr.MapGet("/{id:guid}", GetAsync)
            .WithName("getArrInstance")
            .ProducesProblem(StatusCodes.Status404NotFound);
        arr.MapPost("/", CreateAsync)
            .WithName("createArrInstance")
            .WithSummary("Add a Sonarr/Radarr instance. The answer carries the webhook secret once (password of the *arr webhook connection).")
            .WithDescription("400 arr.kind_invalid, arr.name_invalid, arr.url_invalid, arr.api_key_required, arr.path_mapping_invalid.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        arr.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updateArrInstance")
            .WithSummary("Change an instance. An empty apiKey keeps the stored one, pathMappings is the complete new list, kind is fixed.")
            .WithDescription("Errors as for create, plus 404 arr.not_found.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        arr.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteArrInstance")
            .WithSummary("Remove an instance.")
            .WithDescription("409 arr.instance_in_use while a library still uses it: unlink the libraries first (PUT /libraries/{id}).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        arr.MapPost("/{id:guid}/test", TestAsync)
            .WithName("testArrInstance")
            .WithSummary("Connection test: version, kind and root folders with their mapped Snugshelf path.")
            .WithDescription("Problems of the instance come back as success=false with code arr.unreachable, arr.unauthorized, arr.bad_response, arr.kind_mismatch or arr.api_key_unreadable.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        arr.MapPost("/{id:guid}/webhook-secret", RenewSecretAsync)
            .WithName("renewArrWebhookSecret")
            .WithSummary("Create a new webhook secret. The old one stops working at once.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("/hooks/arr/{instanceId:guid}", WebhookAsync)
            .WithTags("Integrations")
            .WithName("arrWebhook")
            .WithSummary("Webhook of the Sonarr/Radarr webhook connection (On Import, On Rename, On Delete). HTTP Basic: any user name, the webhook secret as password.")
            .WithDescription("Queues a partial scan of the affected folders, debounced per folder (30 s). Paths outside all library folders of the instance are ignored. 401 arr.webhook_unauthorized, 400 arr.webhook_payload_invalid, 429 auth.too_many_attempts.")
            .Accepts<JsonElement>("application/json")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Hooks)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    private static async Task<Ok<IReadOnlyList<ArrInstanceView>>> ListAsync(ArrInstanceService instances, CancellationToken cancellationToken) =>
        TypedResults.Ok(await instances.ListAsync(cancellationToken));

    private static async Task<Results<Ok<ArrInstanceView>, ProblemHttpResult>> GetAsync(Guid id, ArrInstanceService instances, CancellationToken cancellationToken) =>
        await instances.GetAsync(id, cancellationToken) is { } instance
            ? TypedResults.Ok(instance)
            : ApiProblem.Create(StatusCodes.Status404NotFound, ArrErrors.NotFound, "*arr instance not found.");

    private static async Task<Results<Created<ArrInstanceCreated>, ProblemHttpResult>> CreateAsync(
        ArrInstanceInput input, ClaimsPrincipal user, HttpContext context, ArrInstanceService instances, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var result = await instances.CreateAsync(input, actorId, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return result.Value is { } created
            ? TypedResults.Created($"integrations/arr/{created.Instance.Id}", created)
            : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Ok<ArrInstanceView>, ProblemHttpResult>> UpdateAsync(
        Guid id, ArrInstanceInput input, ArrInstanceService instances, CancellationToken cancellationToken)
    {
        var result = await instances.UpdateAsync(id, input, cancellationToken);
        return result.Value is { } view ? TypedResults.Ok(view) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(Guid id, ArrInstanceService instances, CancellationToken cancellationToken)
    {
        var result = await instances.DeleteAsync(id, cancellationToken);
        return result.Value is not null ? TypedResults.NoContent() : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Ok<ArrTestResult>, ProblemHttpResult>> TestAsync(Guid id, ArrInstanceService instances, CancellationToken cancellationToken)
    {
        var result = await instances.TestAsync(id, cancellationToken);
        return result.Value is { } test ? TypedResults.Ok(test) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Ok<ArrWebhookSecret>, ProblemHttpResult>> RenewSecretAsync(
        Guid id, ClaimsPrincipal user, HttpContext context, ArrInstanceService instances, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var result = await instances.RenewWebhookSecretAsync(id, actorId, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        return result.Value is { } secret ? TypedResults.Ok(secret) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    /// <summary>
    /// Secret-Prüfung wie jede Passwortprüfung gedrosselt (CLAUDE.md T9, Review CON-6): erst <see cref="IFailedAttemptThrottle"/>
    /// fragen, dann prüfen. Unbekannte Instanz und falsches Secret sind dieselbe Antwort. Der Payload wird erst nach der
    /// Anmeldung gelesen.
    /// </summary>
    private static async Task<Results<Ok<ArrWebhookOutcome>, ProblemHttpResult>> WebhookAsync(
        Guid instanceId,
        HttpContext context,
        ArrInstanceService instances,
        ArrWebhookReceiver receiver,
        IFailedAttemptThrottle throttle,
        CancellationToken cancellationToken)
    {
        var key = "arr-hook|" + FailedAttemptKeys.Address(context.Connection.RemoteIpAddress);
        if (throttle.RetryAfter(key) is { } wait)
            return ThrottledProblem.Create(context, wait);
        var secret = BasicPassword(context.Request.Headers.Authorization.ToString());
        if (await instances.VerifyWebhookSecretAsync(instanceId, secret, cancellationToken) is null)
        {
            throttle.RecordFailure(key);
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"snugshelf\", charset=\"UTF-8\"";
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, WebhookUnauthorizedCode, "Missing or wrong webhook secret.");
        }
        throttle.RecordSuccess(key);

        if (context.Request.ContentLength > MaxWebhookBytes)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, WebhookPayloadInvalidCode, "The payload is too large.");
        JsonDocument document;
        try
        {
            using var limited = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (limited.Length + read > MaxWebhookBytes)
                    return ApiProblem.Create(StatusCodes.Status400BadRequest, WebhookPayloadInvalidCode, "The payload is too large.");
                limited.Write(buffer, 0, read);
            }
            limited.Position = 0;
            document = await JsonDocument.ParseAsync(limited, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return ApiProblem.Create(StatusCodes.Status400BadRequest, WebhookPayloadInvalidCode, "The payload is not JSON.");
        }
        using (document)
            return TypedResults.Ok(await receiver.HandleAsync(instanceId, document.RootElement, cancellationToken));
    }

    /// <summary>Passwort aus <c>Authorization: Basic</c> (Benutzername beliebig), sonst <c>null</c>.</summary>
    internal static string? BasicPassword(string header)
    {
        if (!AuthenticationHeaderValue.TryParse(header, out var value)
            || !string.Equals(value.Scheme, "Basic", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(value.Parameter))
            return null;
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(value.Parameter));
            var colon = decoded.IndexOf(':', StringComparison.Ordinal);
            return colon < 0 ? null : decoded[(colon + 1)..];
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
