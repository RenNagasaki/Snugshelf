using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Data.Export;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Addons;

public static class AddonDataServices
{
    /// <summary>
    /// Store, secrets, upgrade runner, the store's purge, merge and user deletion participants and the export part
    /// <c>addons</c>. The lookups default to empty; the loader registers its own after this.
    /// </summary>
    public static IServiceCollection AddSnugshelfAddonData(this IServiceCollection services)
    {
        services.TryAddSingleton<IAddonMergePolicies, NoAddonMergePolicies>();
        services.TryAddSingleton<IAddonLifecycleCallbacks, NoAddonLifecycleCallbacks>();
        services.TryAddSingleton<IAddonExportParts, NoAddonExportParts>();
        services.AddSingleton<AddonStoreService>();
        services.AddSingleton<AddonSecretStore>();
        services.AddSingleton<AddonStoreUpgradeRunner>();
        services.AddSingleton<IItemPurgeParticipant, AddonDataPurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, AddonDataMergeParticipant>();
        services.AddSingleton<IUserDeletionStep, AddonUserDeletingStep>();
        services.AddSingleton<IUserDeletionStep, AddonCallbackUserDeletionStep>();
        services.AddSingleton<IUserExportPart, AddonStoreExportPart>();
        return services;
    }
}
