using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Health;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.Themes;
using Snugshelf.Addons.Abstractions.ViewContributions;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>A registration that cannot even be recorded (a lock outside the rank band); refuses the addon with <see cref="Exception.Message"/>.</summary>
public sealed class AddonContributionException(string message) : Exception(message);

/// <summary>
/// The host's <see cref="IFirstPartyBuilder"/> and so its <see cref="IAddonBuilder"/>: records every registration into <see cref="Contributions"/> (the staging
/// registry) and adds handler types to the addon's own <see cref="Services"/>. Checks happen afterwards in
/// <see cref="AddonContributionValidator"/>, so one failing registration never leaves a partial addon behind.
/// </summary>
public sealed class AddonBuilder(AddonContext context) : IFirstPartyBuilder
{
    public AddonContext Context { get; } = context;

    public IServiceCollection Services { get; } = new ServiceCollection();

    public AddonContributions Contributions { get; } = new();

    public void AddJob<THandler>(string name) where THandler : class, IAddonJobHandler
    {
        Contributions.Jobs.Add(new AddonJobRegistration(name, typeof(THandler)));
        Services.TryAddTransient<THandler>();
    }

    public void AddTimer<THandler>(string name, TimeSpan interval) where THandler : class, IAddonTimer => AddTimer<THandler>(name, interval, interval);

    public void AddTimer<THandler>(string name, TimeSpan interval, TimeSpan firstRunAfter) where THandler : class, IAddonTimer
    {
        Contributions.Timers.Add(new AddonTimerRegistration(name, typeof(THandler), interval, firstRunAfter));
        Services.TryAddTransient<THandler>();
    }

    public AddonLockKey AddLock(string name, int rank)
    {
        if (!AddonNames.IsValidLocalName(name))
            throw new AddonContributionException($"lock '{name}': the name does not match {AddonNames.LocalNamePattern}.");
        if (rank is < AddonLockKey.MinRank or > AddonLockKey.MaxRank)
            throw new AddonContributionException($"lock '{name}': rank {rank} is outside the addon band {AddonLockKey.MinRank}..{AddonLockKey.MaxRank}.");
        Contributions.Locks.Add(new AddonLockRegistration(name, rank));
        return new AddonLockKey(Context.Id, name, rank);
    }

    public void AddClientEvent(string name, Func<AddonSubscriber, JsonElement, bool> rule) =>
        Contributions.ClientEvents.Add(new AddonClientEventRegistration(name, rule));

    public void OnItemPurged<THandler>() where THandler : class, IAddonEventHandler<AddonItemPurged> => Subscribe<AddonItemPurged, THandler>();

    public void OnLibraryDeleted<THandler>() where THandler : class, IAddonEventHandler<AddonLibraryDeleted> => Subscribe<AddonLibraryDeleted, THandler>();

    public void OnUserDeleted<THandler>() where THandler : class, IAddonEventHandler<AddonUserDeleted> => Subscribe<AddonUserDeleted, THandler>();

    public void OnItemIdentityChanged<THandler>() where THandler : class, IAddonEventHandler<AddonItemIdentityChanged> =>
        Subscribe<AddonItemIdentityChanged, THandler>();

    private void Subscribe<TEvent, THandler>()
        where TEvent : class
        where THandler : class, IAddonEventHandler<TEvent>
    {
        Contributions.EventSubscriptions.Add(new AddonEventSubscription(typeof(TEvent), typeof(THandler)));
        Services.TryAddTransient<THandler>();
    }

    public void AddAuditKind(string name) => Contributions.AuditKinds.Add(name);

    public void AddCspSource(AddonCspDirective directive, string host) => Contributions.CspSources.Add(new AddonCspSource(directive, host));

    public void AddLibraryCspSource(string libraryType, AddonCspDirective directive, string host)
    {
        ArgumentNullException.ThrowIfNull(libraryType);
        Contributions.LibraryCspSources.Add(new AddonLibraryCspSource(libraryType, new AddonCspSource(directive, host)));
    }

    public void HandleLegacy(string operationId, Func<AddonLegacyRequest, Task<AddonResult>> handler)
    {
        ArgumentNullException.ThrowIfNull(operationId);
        ArgumentNullException.ThrowIfNull(handler);
        Contributions.LegacyOperations.Add(new AddonLegacyOperationRegistration(operationId, handler));
    }

    public void AddSetting<T>(string name, T defaultValue, Func<T, string?>? validate = null) =>
        Contributions.Settings.Add(new AddonSettingRegistration(name, typeof(T), defaultValue,
            validate is null ? null : value => validate((T)value!)));

    public void SetStoreUpgrade<T>() where T : class, IAddonStoreUpgrade
    {
        Contributions.StoreUpgrades.Add(typeof(T));
        Services.TryAddTransient<T>();
    }

    public void AddExportPart<T>() where T : class, IAddonExportPart
    {
        Contributions.ExportParts.Add(typeof(T));
        Services.TryAddTransient<T>();
    }

    public void OnStoreUserDeleted(Func<AddonUserDeletion, CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Contributions.UserDeletedCallbacks.Add(callback);
    }

    public void OnUserDeleting(Func<AddonUserDeleting, CancellationToken, Task<AddonAfterCommitAction?>> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Contributions.UserDeletingCallbacks.Add(callback);
    }

    public void OnStoreItemPurge(Func<AddonItemPurge, CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Contributions.ItemPurgeCallbacks.Add(callback);
    }

    public void OnStoreItemMerge(Func<AddonItemMerge, CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Contributions.ItemMergeCallbacks.Add(callback);
    }

    public void SetMergePolicy(string keyPrefix, AddonMergePolicy policy, AddonMergeCallback? custom = null) =>
        Contributions.MergePolicies.Add(new AddonMergePolicyRegistration(keyPrefix, policy, custom));

    public void AddHousekeepingStep<T>() where T : class, IAddonHousekeepingStep
    {
        Contributions.HousekeepingSteps.Add(typeof(T));
        Services.TryAddTransient<T>();
    }

    public void AddRestoreFollowUpStep<T>() where T : class, IAddonRestoreFollowUpStep
    {
        Contributions.RestoreFollowUpSteps.Add(typeof(T));
        Services.TryAddTransient<T>();
    }

    public void AddStartupStep<T>() where T : class, IAddonStartupStep
    {
        Contributions.StartupSteps.Add(typeof(T));
        Services.TryAddTransient<T>();
    }

    public void AddHomeHub<T>(string name, int order, IReadOnlyDictionary<string, string> titles) where T : class, IAddonHomeHub
    {
        Contributions.Hubs.Add(new AddonHubRegistration(name, typeof(T), order,
            titles is null ? new Dictionary<string, string>() : new Dictionary<string, string>(titles, StringComparer.Ordinal)));
        Services.TryAddTransient<T>();
    }

    public void AddHealthCheck<T>(string name) where T : class, IAddonHealthCheck
    {
        Contributions.HealthChecks.Add(new AddonHealthCheckRegistration(name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public string AddMeter(string name)
    {
        Contributions.Meters.Add(name);
        return Context.Id + "." + name;
    }

    public void AddThemeSource<T>(string name) where T : class, IThemeSource
    {
        Contributions.ThemeSources.Add(new AddonThemeSourceRegistration(name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public IAddonEndpointBuilder MapGet(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler) =>
        Map(HttpMethods.Get, pattern, policy, rateLimit, handler);

    public IAddonEndpointBuilder MapPost(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler) =>
        Map(HttpMethods.Post, pattern, policy, rateLimit, handler);

    public IAddonEndpointBuilder MapPut(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler) =>
        Map(HttpMethods.Put, pattern, policy, rateLimit, handler);

    public IAddonEndpointBuilder MapDelete(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler) =>
        Map(HttpMethods.Delete, pattern, policy, rateLimit, handler);

    public IAddonEndpointBuilder MapGet(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler,
        string name) =>
        Map(HttpMethods.Get, pattern, policy, rateLimit, handler, Named(name));

    public IAddonEndpointBuilder MapPost(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler,
        string name) =>
        Map(HttpMethods.Post, pattern, policy, rateLimit, handler, Named(name));

    public IAddonEndpointBuilder MapPut(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler,
        string name) =>
        Map(HttpMethods.Put, pattern, policy, rateLimit, handler, Named(name));

    public IAddonEndpointBuilder MapDelete(string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit, Func<AddonRequest, Task<AddonResult>> handler,
        string name) =>
        Map(HttpMethods.Delete, pattern, policy, rateLimit, handler, Named(name));

    public void AddLibraryType<T>(string name) where T : class, ILibraryType
    {
        Contributions.LibraryTypes.Add(new AddonLibraryTypeRegistration(name, typeof(T)));
        Services.TryAddSingleton<T>();
    }

    public void AddMetadataProvider<T>(string id) where T : class, IMetadataProvider
    {
        Contributions.MetadataProviders.Add(new AddonMetadataProviderRegistration(id, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddCatalogueProvider<T>(string id) where T : class, ICatalogueProvider
    {
        Contributions.CatalogueProviders.Add(new AddonCatalogueProviderRegistration(id, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddRequestBackend<T>(string kind) where T : class, IRequestBackend
    {
        Contributions.RequestBackends.Add(new AddonRequestBackendRegistration(kind, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddMediaManager<T>(string kind) where T : class, IMediaManager
    {
        Contributions.MediaManagers.Add(new AddonMediaManagerRegistration(kind, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddImportSource<T>(string name) where T : class, IImportSource
    {
        Contributions.ImportSources.Add(new AddonImportSourceRegistration(name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddImportWatchlists<T>(string name) where T : class, IImportWatchlists
    {
        Contributions.ImportWatchlists.Add(new AddonImportCapabilityRegistration(name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddImportAccountProfiles<T>(string name) where T : class, IImportAccountProfiles
    {
        Contributions.ImportAccountProfiles.Add(new AddonImportCapabilityRegistration(name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddImportSelfImport<T>(string name) where T : class, IImportSelfImport
    {
        Contributions.ImportSelfImports.Add(new AddonImportCapabilityRegistration(name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddFeedSource<T>(string name) where T : class, IFeedSource
    {
        Contributions.FeedSources.Add(new AddonFeedSourceRegistration(name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddViewRoute<T>(string pattern) where T : class, IViewContributor
    {
        Contributions.ViewRoutes.Add(new AddonViewRouteRegistration(pattern, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddItemView<T>(params string[] kinds) where T : class, IViewContributor
    {
        Contributions.ItemViews.Add(new AddonItemViewRegistration([.. kinds ?? []], typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddLibraryView<T>(string libraryType) where T : class, IViewContributor
    {
        Contributions.LibraryViews.Add(new AddonLibraryViewRegistration(libraryType, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddLibraryTab<T>(string libraryType, string key) where T : class, IViewContributor
    {
        Contributions.LibraryTabs.Add(new AddonLibraryTabRegistration(libraryType, key, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddSlotSection<T>(string slot, string name) where T : class, IViewContributor
    {
        Contributions.SlotSections.Add(new AddonSlotSectionRegistration(slot, name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddNavigationEntry<T>(string key) where T : class, IViewContributor
    {
        Contributions.NavigationEntries.Add(new AddonNavigationEntryRegistration(key, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddSettingsTab<T>(string key) where T : class, IViewContributor
    {
        Contributions.SettingsTabs.Add(new AddonSettingsTabRegistration(key, typeof(T)));
        Services.TryAddTransient<T>();
    }

    public void AddNotificationKind<T>(string name) where T : class, IAddonNotificationDetails
    {
        Contributions.NotificationKinds.Add(new AddonNotificationKindRegistration(name, typeof(T)));
        Services.TryAddTransient<T>();
    }

    private static string Named(string name) => name ?? throw new ArgumentNullException(nameof(name));

    private AddonEndpointDescriptor Map(string method, string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit,
        Func<AddonRequest, Task<AddonResult>> handler, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(handler);
        var descriptor = new AddonEndpointDescriptor(method, pattern, policy, rateLimit, handler, name);
        Contributions.Endpoints.Add(descriptor);
        return descriptor;
    }
}
