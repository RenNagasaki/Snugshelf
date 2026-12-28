using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Addons.Abstractions.Settings;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Items;
using Snugshelf.Integrations.Managers;
using Snugshelf.Server.Addons.Services;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>Builds an addon's own service provider: its registrations plus the host services of the contract.</summary>
public interface IAddonServiceProviderFactory
{
    /// <summary>The standalone store of <paramref name="addonId"/> with the configured per-addon limit.</summary>
    AddonStore CreateStore(string addonId);

    ServiceProvider Build(AddonBuilder builder, AddonStore store, IReadOnlyDictionary<string, object?> settings);
}

public sealed class AddonServiceProviderFactory(IServiceProvider host, SnugshelfSettings settings) : IAddonServiceProviderFactory
{
    public AddonStore CreateStore(string addonId) =>
        AddonStore.Standalone(addonId, host.GetRequiredService<AddonStoreService>(), host.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>(),
            (long)settings.Addons.StoreLimitMiB * 1024 * 1024);

    public ServiceProvider Build(AddonBuilder builder, AddonStore store, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(values);
        var context = builder.Context;
        var contributions = builder.Contributions;
        // Added after the addon's own registrations, so a host service always wins over one the addon registered.
        var services = builder.Services;
        services.AddSingleton(context);
        services.AddSingleton(context.LoggerFactory);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(context.TimeProvider);
        services.AddSingleton<IAddonStore>(store);
        services.AddSingleton<IAddonJobScheduler>(new AddonJobScheduler(context, contributions, host.GetRequiredService<IJobScheduler>()));
        services.AddSingleton<IAddonLocks>(new AddonLocks(context, contributions, host.GetRequiredService<IJobLock>()));
        services.AddSingleton<IAddonClientEvents>(new AddonClientEvents(context, contributions, host.GetRequiredService<IEventBus>(),
            host.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()));
        services.AddSingleton<IAddonAudit>(new AddonAudit(context, contributions, host.GetRequiredService<ISecurityAudit>()));
        services.AddSingleton<IAddonNotices>(new AddonNotices(context, host.GetRequiredService<IAdminNotices>()));
        services.AddSingleton<IAddonSettings>(new AddonSettings(context, contributions, values));
        services.AddSingleton<IAddonSecrets>(new AddonSecrets(context, host.GetRequiredService<AddonSecretStore>(),
            host.GetRequiredService<IDataProtectionProvider>()));
        services.AddSingleton<IAddonServices>(new AddonServices(context, host.GetRequiredService<AddonServiceStore>()));
        var events = host.GetRequiredService<IServiceEventsFactory>().For(context.Id);
        services.AddSingleton(events.MediaManager);
        services.AddSingleton(events.RequestBackend);
        services.AddSingleton<IAddonHttpClients>(new AddonHttpClients(context, host.GetRequiredService<IHttpClientFactory>()));
        services.AddSingleton<IAddonNotifications>(new AddonNotifications(context, contributions, host.GetRequiredService<INotificationPublisher>()));
        var query = new AddonItemQuery(
            host.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>(), host.GetRequiredService<IItemVisibilityCache>(), host.GetRequiredService<IItemKinds>());
        services.AddSingleton<IItemQuery>(query);
        services.AddSingleton<ILibraryQuery>(query);
        services.AddSingleton<IItemSections>(new AddonItemSections(host));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }
}
