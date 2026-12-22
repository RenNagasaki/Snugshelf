using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;
using Snugshelf.Integrations.Registries;
using Snugshelf.Server.Addons.Services;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// The webhook of addon services <c>POST /hooks/addon/{serviceId}</c> (decision 9 of plan <c>m8-ext-requests-managers</c>):
/// checked and throttled like <c>/hooks/arr/{instanceId}</c>, then the raw body goes to the row's media manager and request
/// backend.
/// </summary>
public static class AddonWebhookEndpoints
{
    /// <summary>The largest accepted body.</summary>
    public const int MaxWebhookBytes = 1024 * 1024;

    public const string WebhookUnauthorizedCode = "service.webhook_unauthorized";

    public const string WebhookPayloadTooLargeCode = "service.webhook_payload_too_large";

    public static RouteGroupBuilder MapAddonWebhook(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/hooks/addon/{serviceId:guid}", WebhookAsync)
            .WithTags("Integrations")
            .WithName("addonServiceWebhook")
            .WithSummary("Webhook of an addon service. HTTP Basic: any user name, the service's webhook secret as password.")
            .WithDescription("The raw body (any content type, at most 1 MiB) and its content type go to the service's media manager, then to its request backend; 204 also when the addon fails to handle it. An unknown service, a service without webhook secret, a service of an unavailable addon and a wrong secret answer the same 401 service.webhook_unauthorized. 413 service.webhook_payload_too_large, 429 auth.too_many_attempts.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Hooks)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    /// <summary>
    /// Throttle first, then the secret; every refusal is the same 401 and counts as a failed attempt. The body is read only
    /// after the check. A built-in point runs unwrapped, an addon point through its guard (a failure is reported there).
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> WebhookAsync(
        Guid serviceId,
        HttpContext context,
        IDbContextFactory<SnugshelfDbContext> contexts,
        IServiceSnapshots snapshots,
        IMediaManagerRegistry managerRegistry,
        IRequestBackendRegistry backendRegistry,
        IMediaManagers managers,
        IRequestBackends backends,
        AddonServiceStore store,
        IFailedAttemptThrottle throttle,
        CancellationToken cancellationToken)
    {
        var key = "service-hook|" + FailedAttemptKeys.Address(context.Connection.RemoteIpAddress);
        if (throttle.RetryAfter(key) is { } wait)
            return ThrottledProblem.Create(context, wait);
        var secret = BasicPassword(context.Request.Headers.Authorization.ToString());
        ServiceRow? row;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            row = await db.ExternalServices.AsNoTracking().Where(s => s.Id == serviceId)
                .Select(s => new ServiceRow(s.AddonId, s.Kind, s.Points, s.WebhookSecretHash)).SingleOrDefaultAsync(cancellationToken);
        }
        var (managerPoint, backendPoint) = (false, false);
        if (row is not null && ServiceWebhookSecrets.Matches(row.WebhookSecretHash, secret))
        {
            var snapshot = await snapshots.TakeAsync(cancellationToken);
            managerPoint = managerRegistry.AvailableFor(snapshot, row.AddonId, row.Kind, row.Points) is not null;
            backendPoint = backendRegistry.AvailableFor(snapshot, row.AddonId, row.Kind, row.Points) is not null;
        }
        if (!managerPoint && !backendPoint)
        {
            throttle.RecordFailure(key);
            context.Response.Headers.WWWAuthenticate = "Basic realm=\"snugshelf\", charset=\"UTF-8\"";
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, WebhookUnauthorizedCode, "Missing or wrong webhook secret.");
        }
        throttle.RecordSuccess(key);

        if (await ReadBodyAsync(context.Request, cancellationToken) is not { } body)
            return ApiProblem.Create(StatusCodes.Status413PayloadTooLarge, WebhookPayloadTooLargeCode, "The payload is too large.");
        if (await store.GetAsync(row!.AddonId, serviceId, cancellationToken) is not { } service)
            return TypedResults.NoContent();
        var webhook = new ServiceWebhook(body, context.Request.ContentType);
        if (managerPoint && managers.For(row.AddonId, row.Kind) is { } manager)
            await manager.HandleWebhookAsync(service, webhook, cancellationToken);
        if (backendPoint && backends.For(row.AddonId, row.Kind) is { } backend)
            await backend.HandleWebhookAsync(service, webhook, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>The body, or <c>null</c> when it is larger than <see cref="MaxWebhookBytes"/>.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxWebhookBytes)
            return null;
        using var limited = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (limited.Length + read > MaxWebhookBytes)
                return null;
            limited.Write(buffer, 0, read);
        }
        return limited.ToArray();
    }

    private sealed record ServiceRow(string AddonId, string Kind, string Points, string? WebhookSecretHash);

    /// <summary>The password of <c>Authorization: Basic</c> (any user name), else <c>null</c>; shared with the *arr webhook.</summary>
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
