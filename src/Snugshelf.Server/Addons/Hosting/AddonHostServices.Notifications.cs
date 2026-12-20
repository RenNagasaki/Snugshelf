using Snugshelf.Core.Notifications;
using Snugshelf.Data.Notifications;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Addons.Hosting;

public static class AddonNotificationRegistration
{
    /// <summary>
    /// Notification kinds of addons (D168): <see cref="AddonNotificationKinds"/> becomes the kind registry (added
    /// unconditionally, so it wins over the core-only default registered with <c>TryAdd</c>) and the display source of
    /// addon kinds. Each addon's <see cref="Snugshelf.Addons.Abstractions.Notifications.IAddonNotifications"/> is built
    /// per addon in <see cref="AddonServiceProviderFactory"/>.
    /// </summary>
    public static IServiceCollection AddAddonNotificationKinds(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<AddonNotificationKinds>();
        services.AddSingleton<INotificationKinds>(sp => sp.GetRequiredService<AddonNotificationKinds>());
        services.AddSingleton<INotificationKindDetails>(sp => sp.GetRequiredService<AddonNotificationKinds>());
        return services;
    }
}
