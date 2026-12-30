using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Data;
using Snugshelf.Core.Events;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Home;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Import.Registries;
using Snugshelf.Integrations.Feeds.Registries;
using Snugshelf.Integrations.Managers;
using Snugshelf.Integrations.Registries;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;
using Snugshelf.Server.Addons.DataDeletion;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Addons.Install;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Addons.Repositories;
using Snugshelf.Server.Addons.Services;
using Snugshelf.Server.Addons.Startup;
using Snugshelf.Server.Health;

namespace Snugshelf.Server.Addons.Hosting;

public static class AddonHostRegistration
{
    /// <summary>
    /// The addon host: loader (start step 8a), registries and every adapter the core asks. The catalogs are added
    /// unconditionally, so they win over the empty defaults the core registers with <c>TryAdd</c>, in either order.
    /// </summary>
    public static IServiceCollection AddSnugshelfAddons(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient();
        services.AddAddonImageClients();
        services.AddSingleton<AddonRegistry>();
        services.AddSingleton<AddonFailureGuard>();
        services.AddSingleton<AddonEventDispatcher>();
        services.AddSingleton<IAddonServiceProviderFactory, AddonServiceProviderFactory>();
        services.AddAddonLoading();
        services.AddAddonLegacyOperations();
        services.AddSingleton<IAddonAvailability, AddonAvailability>();
        services.AddSingleton<IBuiltInLibraryTypes, ServiceLibraryTypes>();
        services.AddSingleton<ContractLibraryTypes>();
        services.AddSingleton<ContractViews>();
        services.AddSingleton<AddonProviderCalls>();
        services.AddSingleton<IBuiltInProviderIds, MetadataBuiltInProviderIds>();
        services.AddSingleton<ContractMetadataProviders>();
        services.AddSingleton<IMetadataProviders>(sp => sp.GetRequiredService<ContractMetadataProviders>());
        services.AddSingleton<ContractCatalogueProviders>();
        services.AddSingleton<ICatalogueProviders>(sp => sp.GetRequiredService<ContractCatalogueProviders>());
        services.AddSingleton<IProviderSnapshots, ContractProviderSnapshots>();
        services.AddSingleton<AddonServiceCalls>();
        services.AddSingleton<ContractServices>();
        services.AddSingleton<IRequestBackends>(sp => sp.GetRequiredService<ContractServices>());
        services.AddSingleton<IMediaManagers>(sp => sp.GetRequiredService<ContractServices>());
        services.AddSingleton<IServiceSnapshots, ContractServiceSnapshots>();
        services.AddSingleton<ServicePointReconciliation>();
        services.AddSingleton<AddonImportCalls>();
        services.AddSingleton<ContractImportSources>();
        services.AddSingleton<IImportSources>(sp => sp.GetRequiredService<ContractImportSources>());
        services.AddSingleton<IImportSourceSnapshots, ContractImportSourceSnapshots>();
        services.AddSingleton<ContractFeedSources>();
        services.AddSingleton<IFeedSources>(sp => sp.GetRequiredService<ContractFeedSources>());
        services.AddSingleton<IFeedSourceSnapshots, ContractFeedSourceSnapshots>();
        services.AddSingleton<AddonServiceStore>();
        services.AddSingleton<IServiceEventsFactory, ServiceEventsFactory>();
        services.AddManagerEvents();
        services.AddManagerDateAdded();

        services.AddSingleton<IJobKindCatalog, AddonJobKindCatalog>();
        services.AddSingleton<IAddonLockCatalog, AddonLockCatalog>();
        services.AddSingleton<IClientEventRuleSource, AddonClientEventRules>();
        services.AddSingleton<IAddonMergePolicies, AddonMergePolicies>();
        services.AddSingleton<IAddonLifecycleCallbacks, AddonLifecycleCallbacks>();
        services.AddSingleton<IAddonExportParts, AddonExportParts>();
        services.AddSingleton<IAddonRestoreStepSource, AddonRestoreSteps>();
        services.AddSingleton<IStartupStep, AddonStartupSteps>();
        services.AddSingleton<IHousekeepingStep, AddonHousekeepingSteps>();
        services.AddSingleton<IHomeHub, AddonHomeHubs>();
        services.AddSingleton<IThemeSourceProvider, AddonThemeSources>();
        services.AddAddonNotificationKinds();
        services.AddAddonInstall();
        services.AddAddonRepositories();
        services.AddAddonStartup();
        services.AddAddonDataDeletion();
        services.AddHealthChecks().AddCheck<AddonsHealthCheck>(AddonsHealthCheck.Name, tags: [HealthEndpoints.ReadyTag]);

        services.AddSingleton<AddonTimers>();
        services.AddHostedService(sp => sp.GetRequiredService<AddonTimers>());
        services.AddSingleton<IShutdownStep, AddonShutdownStep>();

        services.AddSingleton<AddonEndpointInvoker>();
        services.AddSingleton<AddonEndpointDataSource>();
        services.AddExceptionHandler<AddonFailureExceptionHandler>();
        return services;
    }
}
