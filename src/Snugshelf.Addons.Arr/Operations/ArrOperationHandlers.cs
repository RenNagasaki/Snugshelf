using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.Arr;

/// <summary>From a request of the host to the service that answers it. The host has checked the caller, for the webhook its secret.</summary>
internal static class ArrOperationHandlers
{
    public static Task<AddonResult> ListInstancesAsync(AddonLegacyRequest request) => Instances(request).ListAsync(request.RequestAborted);

    public static Task<AddonResult> GetInstanceAsync(AddonLegacyRequest request) => Instances(request).GetAsync(Id(request, "id"), request.RequestAborted);

    public static async Task<AddonResult> CreateInstanceAsync(AddonLegacyRequest request) =>
        await Instances(request).CreateAsync(await BodyAsync<ArrInstanceInput>(request).ConfigureAwait(false), request.UserId, request.RequestAborted)
            .ConfigureAwait(false);

    public static async Task<AddonResult> UpdateInstanceAsync(AddonLegacyRequest request) =>
        await Instances(request).UpdateAsync(Id(request, "id"), await BodyAsync<ArrInstanceInput>(request).ConfigureAwait(false), request.RequestAborted)
            .ConfigureAwait(false);

    public static Task<AddonResult> DeleteInstanceAsync(AddonLegacyRequest request) => Instances(request).DeleteAsync(Id(request, "id"), request.RequestAborted);

    public static Task<AddonResult> TestInstanceAsync(AddonLegacyRequest request) =>
        request.Services.GetRequiredService<ArrConnectionTest>().RunAsync(Id(request, "id"), request.RequestAborted);

    public static Task<AddonResult> RenewWebhookSecretAsync(AddonLegacyRequest request) =>
        Instances(request).RenewWebhookSecretAsync(Id(request, "id"), request.UserId, request.RequestAborted);

    public static Task<AddonResult> ListLibraryCoverageAsync(AddonLegacyRequest request) => Instances(request).ListLibraryCoverageAsync(request.RequestAborted);

    public static async Task<AddonResult> CreateTargetAsync(AddonLegacyRequest request) =>
        await Targets(request).CreateAsync(Id(request, "id"), await BodyAsync<ArrRequestTargetInput>(request).ConfigureAwait(false), request.RequestAborted)
            .ConfigureAwait(false);

    public static async Task<AddonResult> UpdateTargetAsync(AddonLegacyRequest request) =>
        await Targets(request).UpdateAsync(Id(request, "targetId"), await BodyAsync<ArrRequestTargetInput>(request).ConfigureAwait(false), request.RequestAborted)
            .ConfigureAwait(false);

    public static Task<AddonResult> DeleteTargetAsync(AddonLegacyRequest request) =>
        Targets(request).DeleteAsync(Id(request, "targetId"), request.RequestAborted);

    public static async Task<AddonResult> WebhookAsync(AddonLegacyRequest request) =>
        await request.Services.GetRequiredService<ArrWebhookReceiver>()
            .HandleAsync(Id(request, "instanceId"), await request.ReadJsonAsync<JsonElement>().ConfigureAwait(false), request.RequestAborted).ConfigureAwait(false);

    private static ArrInstanceService Instances(AddonLegacyRequest request) => request.Services.GetRequiredService<ArrInstanceService>();

    private static ArrTargetService Targets(AddonLegacyRequest request) => request.Services.GetRequiredService<ArrTargetService>();

    private static Guid Id(AddonLegacyRequest request, string name) => Guid.Parse(request.RouteValues[name]);

    private static async Task<T> BodyAsync<T>(AddonLegacyRequest request) where T : class =>
        await request.ReadJsonAsync<T>().ConfigureAwait(false) ?? throw new JsonException("The body is empty.");
}
