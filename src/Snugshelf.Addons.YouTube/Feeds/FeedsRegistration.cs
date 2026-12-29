using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.YouTube;

/// <summary>Feed job, notification check, notification kind and retention.</summary>
internal static class FeedsRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddJob<YouTubeFeedsJob>(YouTubeNames.FeedsJob);
        builder.AddTimer<YouTubeFeedsTimer>(YouTubeNames.FeedsTimer, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(1));
        builder.AddJob<YouTubeNotificationCheckJob>(YouTubeNames.NotificationCheckJob);
        builder.AddTimer<YouTubeNotificationCheckTimer>(YouTubeNames.NotificationCheckTimer, TimeSpan.FromDays(1), TimeSpan.FromMinutes(15));
        builder.AddNotificationKind<YouTubeVideoDetails>(YouTubeNames.VideoNotification);
        builder.Services.AddSingleton<YouTubeRetentionProgress>();
        builder.AddHousekeepingStep<YouTubeRetentionStep>();
    }
}
