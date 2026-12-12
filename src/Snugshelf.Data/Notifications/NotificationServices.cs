using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.Notifications;

/// <summary>Registration of the notification box (D155): publisher, queries and the retention step.</summary>
public static class NotificationServices
{
    public static IServiceCollection AddSnugshelfNotifications(this IServiceCollection services)
    {
        services.AddSingleton<INotificationPublisher, NotificationPublisher>();
        services.AddSingleton<NotificationService>();
        services.AddSingleton<INotificationDetailSource, RequestAvailableDetails>();
        services.AddSingleton<INotificationDetailSource, EpisodeOnShelfDetails>();
        services.AddSingleton<INotificationDetailSource, EpisodeAiredDetails>();
        services.AddSingleton<IHousekeepingStep, NotificationRetentionStep>();
        return services;
    }
}
