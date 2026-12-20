using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.Notifications;

/// <summary>
/// Registration of the notification box (D155): publisher, queries and the retention step. The kind registry defaults to
/// the core kinds (<see cref="CoreNotificationKinds"/>); the addon host replaces it with core plus addon kinds (D168).
/// </summary>
public static class NotificationServices
{
    public static IServiceCollection AddSnugshelfNotifications(this IServiceCollection services)
    {
        services.TryAddSingleton<INotificationKinds, CoreNotificationKinds>();
        services.AddSingleton<INotificationPublisher, NotificationPublisher>();
        services.AddSingleton<NotificationService>();
        services.AddSingleton<INotificationDetailSource, RequestAvailableDetails>();
        services.AddSingleton<INotificationDetailSource, EpisodeOnShelfDetails>();
        services.AddSingleton<INotificationDetailSource, EpisodeAiredDetails>();
        services.AddSingleton<IHousekeepingStep, NotificationRetentionStep>();
        return services;
    }
}

/// <summary>The core kinds only, in <see cref="NotificationKinds.Core"/> order.</summary>
public sealed class CoreNotificationKinds : INotificationKinds
{
    public Task<IReadOnlyList<string>> RegisteredAsync(CancellationToken cancellationToken) => Task.FromResult(NotificationKinds.Core);
}
