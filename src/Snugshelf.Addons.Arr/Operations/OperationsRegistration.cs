using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Arr;

/// <summary>The operations of the host's API for instances, request targets and the webhook.</summary>
internal static class OperationsRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<ArrViews>();
        builder.Services.AddSingleton<ArrInstanceService>();
        builder.Services.AddSingleton<ArrTargetService>();
        builder.Services.AddSingleton<ArrConnectionTest>();
        builder.Services.AddSingleton<ArrWebhookReceiver>();

        builder.AddAuditKind(ArrInstanceService.SecretIssuedAudit);

        builder.HandleLegacy(ArrOperations.ListArrInstances, ArrOperationHandlers.ListInstancesAsync);
        builder.HandleLegacy(ArrOperations.GetArrInstance, ArrOperationHandlers.GetInstanceAsync);
        builder.HandleLegacy(ArrOperations.CreateArrInstance, ArrOperationHandlers.CreateInstanceAsync);
        builder.HandleLegacy(ArrOperations.UpdateArrInstance, ArrOperationHandlers.UpdateInstanceAsync);
        builder.HandleLegacy(ArrOperations.DeleteArrInstance, ArrOperationHandlers.DeleteInstanceAsync);
        builder.HandleLegacy(ArrOperations.TestArrInstance, ArrOperationHandlers.TestInstanceAsync);
        builder.HandleLegacy(ArrOperations.RenewArrWebhookSecret, ArrOperationHandlers.RenewWebhookSecretAsync);
        builder.HandleLegacy(ArrOperations.ListArrLibraryCoverage, ArrOperationHandlers.ListLibraryCoverageAsync);
        builder.HandleLegacy(ArrOperations.CreateArrRequestTarget, ArrOperationHandlers.CreateTargetAsync);
        builder.HandleLegacy(ArrOperations.UpdateArrRequestTarget, ArrOperationHandlers.UpdateTargetAsync);
        builder.HandleLegacy(ArrOperations.DeleteArrRequestTarget, ArrOperationHandlers.DeleteTargetAsync);
        builder.HandleLegacy(ArrOperations.ArrWebhook, ArrOperationHandlers.WebhookAsync);
    }
}
