using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Health;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.Themes;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>A registration that cannot even be recorded (a lock outside the rank band); refuses the addon with <see cref="Exception.Message"/>.</summary>
public sealed class AddonContributionException(string message) : Exception(message);

/// <summary>
/// The host's <see cref="IAddonBuilder"/>: records every registration into <see cref="Contributions"/> (the staging
/// registry) and adds handler types to the addon's own <see cref="Services"/>. Checks happen afterwards in
/// <see cref="AddonContributionValidator"/>, so one failing registration never leaves a partial addon behind.
/// </summary>
public sealed class AddonBuilder(AddonContext context) : IAddonBuilder
{
    public AddonContext Context { get; } = context;

    public IServiceCollection Services { get; } = new ServiceCollection();

    public AddonContributions Contributions { get; } = new();

    public void AddJob<THandler>(string name) where THandler : class, IAddonJobHandler
    {
        Contributions.Jobs.Add(new AddonJobRegistration(name, typeof(THandler)));
        Services.TryAddTransient<THandler>();
    }

    public void AddTimer<THandler>(string name, TimeSpan interval) where THandler : class, IAddonTimer
    {
        Contributions.Timers.Add(new AddonTimerRegistration(name, typeof(THandler), interval));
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

    private AddonEndpointDescriptor Map(string method, string pattern, AddonEndpointPolicy policy, AddonRateLimit rateLimit,
        Func<AddonRequest, Task<AddonResult>> handler)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(handler);
        var descriptor = new AddonEndpointDescriptor(method, pattern, policy, rateLimit, handler);
        Contributions.Endpoints.Add(descriptor);
        return descriptor;
    }
}
