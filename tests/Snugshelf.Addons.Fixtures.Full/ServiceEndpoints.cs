using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// Registers <c>bookshop</c> and <c>vault</c> and the admin endpoints the service tests drive: services and targets through
/// <see cref="IAddonServices"/> (a refusal answers its <see cref="AddonServiceCodes"/> code, with the refused code and the
/// pending actions in the detail), the webhook secret (with <c>?audited=true</c> under the addon's own audit kind), and
/// <c>PUT state</c>, which replaces each part of <see cref="ServiceStateWrite"/> present in the body.
/// </summary>
public static class ServiceEndpoints
{
    internal static void Register(IAddonBuilder builder)
    {
        builder.Services.AddSingleton<ServiceModes>();
        builder.Services.AddSingleton(BookshopOptions.Of(builder.Context.Folder));
        builder.AddRequestBackend<BookshopBackend>(BookshopBackend.Kind);
        builder.AddMediaManager<VaultManager>(VaultManager.Kind);

        builder.MapPost("services", AddonEndpointPolicy.Admin, AddonRateLimit.Api, CreateServiceAsync)
            .Accepts<ServiceCreate>().Produces<ServiceCreatedView>(201);
        builder.MapPost("services/{id}/targets", AddonEndpointPolicy.Admin, AddonRateLimit.Api, CreateTargetAsync)
            .Accepts<ServiceTargetCreate>().Produces<ServiceTargetRecord>(201);
        builder.MapPost("services/{id}/webhook-secret", AddonEndpointPolicy.Admin, AddonRateLimit.Api, IssueWebhookSecretAsync)
            .Produces<WebhookSecretIssued>();
        builder.MapPut("state", AddonEndpointPolicy.Admin, AddonRateLimit.Api, PutStateAsync).Accepts<ServiceStateWrite>();
    }

    private static IAddonServices Services(AddonRequest request) => request.Services.GetRequiredService<IAddonServices>();

    private static ServiceSecretAudit Audit(AddonRequest request) => new(FullAddon.ServiceSecretAuditKind, request.UserId);

    private static async Task<AddonResult> CreateServiceAsync(AddonRequest request)
    {
        var body = await request.ReadJsonAsync<ServiceCreate>();
        if (body is null)
            return AddonResult.Problem("invalid_request", 400, "A body { kind, name, baseUrl, settings, secret } is required.");
        var input = new ServiceInput(body.Kind, body.Name, body.BaseUrl, body.Settings.GetRawText(), body.Secret);
        return await GuardAsync(async () =>
        {
            if (!body.WithWebhookSecret)
            {
                var service = await Services(request).CreateAsync(input, request.RequestAborted);
                return AddonResult.Json(new ServiceCreatedView(service.Id, service, null), 201);
            }
            var created = await Services(request).CreateAsync(input, Audit(request), request.RequestAborted);
            return AddonResult.Json(new ServiceCreatedView(created.Service.Id, created.Service, created.WebhookSecret), 201);
        });
    }

    private static async Task<AddonResult> CreateTargetAsync(AddonRequest request)
    {
        if (!Guid.TryParse(request.RouteValues["id"], out var serviceId))
            return AddonResult.Problem("invalid_request", 400, "The service id is not a GUID.");
        var body = await request.ReadJsonAsync<ServiceTargetCreate>();
        if (body is null)
            return AddonResult.Problem("invalid_request", 400, "A body { contentKind, name, quality, isDefault, settings } is required.");
        return await GuardAsync(async () => AddonResult.Json(await Services(request).CreateTargetAsync(serviceId,
            new ServiceTargetInput(body.ContentKind, body.Name, body.Quality, body.IsDefault, body.Settings.GetRawText()), request.RequestAborted), 201));
    }

    private static async Task<AddonResult> IssueWebhookSecretAsync(AddonRequest request)
    {
        if (!Guid.TryParse(request.RouteValues["id"], out var serviceId))
            return AddonResult.Problem("invalid_request", 400, "The service id is not a GUID.");
        return await GuardAsync(async () => AddonResult.Json(new WebhookSecretIssued(request.GetQuery("audited") == "true"
            ? await Services(request).IssueWebhookSecretAsync(serviceId, Audit(request), request.RequestAborted)
            : await Services(request).IssueWebhookSecretAsync(serviceId, request.RequestAborted))));
    }

    private static async Task<AddonResult> PutStateAsync(AddonRequest request)
    {
        var body = await request.ReadJsonAsync<JsonObject>();
        if (body is null)
            return AddonResult.Problem("invalid_request", 400, "A body with entries, progress, holdings, vaultFiles, vaultRemoved or modes is required.");
        ServiceStateWrite write;
        try
        {
            write = body.Deserialize<ServiceStateWrite>(ServiceState.Json) ?? new ServiceStateWrite();
        }
        catch (JsonException e)
        {
            return AddonResult.Problem("invalid_state", 400, e.Message);
        }
        if (Problem(write) is { } problem)
            return AddonResult.Problem("invalid_state", 400, problem);

        var store = request.Services.GetRequiredService<IAddonStore>();
        var ct = request.RequestAborted;
        if (body.ContainsKey("entries"))
            await ServiceState.WriteAsync(store, ServiceState.BookshopEntries, write.Entries ?? [], ct);
        if (body.ContainsKey("progress"))
        {
            if (write.Progress is { } progress)
                await ServiceState.WriteAsync(store, ServiceState.BookshopProgress, progress, ct);
            else
                await store.DeleteAsync(AddonStoreTarget.Global(), ServiceState.BookshopProgress, null, ct);
        }
        if (body.ContainsKey("holdings"))
            await ServiceState.WriteAsync(store, ServiceState.BookshopHoldings, write.Holdings ?? [], ct);
        if (body.ContainsKey("vaultFiles"))
            await ServiceState.WriteAsync(store, ServiceState.VaultFiles, write.VaultFiles ?? [], ct);
        if (body.ContainsKey("vaultRemoved"))
            await ServiceState.WriteAsync(store, ServiceState.VaultRemoved, write.VaultRemoved ?? [], ct);
        if (body.ContainsKey("modes"))
            request.Services.GetRequiredService<ServiceModes>().Replace(write.Modes ?? new Dictionary<string, string>());
        return AddonResult.NoContent();
    }

    private static string? Problem(ServiceStateWrite write)
    {
        if (write.Entries?.FirstOrDefault(e => !BookshopEntry.IsState(e.State)) is { } entry)
            return $"The entry '{entry.EntryKey}' has the unknown state '{entry.State}'.";
        if (write.Progress is < 0 or > 1)
            return "The progress lies outside 0 to 1.";
        if (write.Modes?.FirstOrDefault(m => !ServiceModes.Allows(m.Key, m.Value)) is { Key: not null } mode)
            return $"'{mode.Key}' -> '{mode.Value}' is not a member ({string.Join(", ", ServiceModes.Members.Order(StringComparer.Ordinal))}) "
                + $"with a mode ({string.Join(", ", ServiceModes.ModeNames.Order(StringComparer.Ordinal))}, {ServiceModes.AfterPrefix}<seconds>; "
                + $"{ServiceModes.EachPrefix}<seconds> only on {string.Join(", ", FullImportSource.Lists)}, "
                + $"{ServiceModes.BadEngine} only on {FullFeedSource.PlayMember}, {ServiceModes.Invalid} only on {FullFeedSource.ResolveMember}).";
        return null;
    }

    private static async Task<AddonResult> GuardAsync(Func<Task<AddonResult>> call)
    {
        try
        {
            return await call();
        }
        catch (AddonServiceException e)
        {
            var status = e.Code switch
            {
                AddonServiceCodes.NotFound => 404,
                AddonServiceCodes.Conflict or AddonServiceCodes.Busy => 409,
                _ => 400,
            };
            var refused = e.RefusedCode is { } code ? $" [{code}{(e.PendingActions is { } pending ? $": {pending}" : "")}]" : "";
            return AddonResult.Problem(e.Code, status, e.Message + refused);
        }
    }
}

/// <param name="Settings">The service settings JSON (<c>bookshop</c>: any object; <c>vault</c>: <c>{ "roots": [...], "removeEntry": bool }</c>).</param>
/// <param name="Secret">The service secret, stored encrypted by the host.</param>
/// <param name="WithWebhookSecret">Creates the webhook secret and its audit entry in the same transaction.</param>
public sealed record ServiceCreate(string Kind, string Name, string BaseUrl, JsonElement Settings, string? Secret, bool WithWebhookSecret = false);

/// <param name="WebhookSecret">The webhook secret in plain text when it was asked for, else <c>null</c>.</param>
public sealed record ServiceCreatedView(Guid Id, ServiceRecord Service, string? WebhookSecret);

/// <param name="Settings">The target settings JSON, for <c>bookshop</c> <c>{ "shelf": "&lt;name&gt;" }</c>.</param>
public sealed record ServiceTargetCreate(string ContentKind, string Name, string Quality, bool IsDefault, JsonElement Settings);

/// <param name="Secret">The webhook secret in plain text, returned once.</param>
public sealed record WebhookSecretIssued(string Secret);

/// <summary>
/// The body of <c>PUT state</c>: every member present replaces its part (<c>progress: null</c> clears the download).
/// </summary>
/// <param name="Entries">The bookshop entries (<see cref="ServiceState.BookshopEntries"/>).</param>
/// <param name="Progress">The download progress of every known bookshop entry, 0 to 1.</param>
/// <param name="Holdings">The bookshop holdings (<see cref="ServiceState.BookshopHoldings"/>).</param>
/// <param name="VaultFiles">The vault files (<see cref="ServiceState.VaultFiles"/>).</param>
/// <param name="VaultRemoved">The entry keys the vault removed after a delete (<see cref="ServiceState.VaultRemoved"/>).</param>
/// <param name="Modes">
/// The failure modes, member (<c>bookshop.send</c>, <c>vault.resolve</c>, <c>fullimport.items</c>, <c>fullfeed.fetch</c>, ...) to mode
/// (<c>throw</c>, <c>slow</c>, <c>badKey</c>; <c>badEngine</c> on <c>fullfeed.play</c>, <c>invalid</c> on <c>fullfeed.resolve</c>).
/// </param>
public sealed record ServiceStateWrite(
    IReadOnlyList<BookshopEntry>? Entries = null,
    double? Progress = null,
    IReadOnlyList<BookshopHolding>? Holdings = null,
    IReadOnlyList<VaultFile>? VaultFiles = null,
    IReadOnlyList<string>? VaultRemoved = null,
    IReadOnlyDictionary<string, string>? Modes = null);
