using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Data.Social;

/// <summary>Registration of reviews and recommendations (D155).</summary>
public static class SocialServices
{
    public static IServiceCollection AddSnugshelfSocial(this IServiceCollection services)
    {
        services.AddSingleton<ReviewService>();
        services.AddSingleton<RecommendationService>();
        services.AddSingleton<UserBlockService>();
        services.AddSingleton<INotificationDetailSource, RecommendationDetails>();
        return services;
    }
}
