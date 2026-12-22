using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Kinds.Feeds;
using Snugshelf.Server.Views.Kinds.YouTube;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>The routes of Live TV, link, about and the own settings, and the YouTube library page and settings tab as built-in contributions (plan T11, D168 (2)), the core feed view and feed entry page.</summary>
public static class OtherViewServices
{
    public static IServiceCollection AddOtherViews(this IServiceCollection services)
    {
        services.AddSingleton<WebUiPages>();
        services.AddSingleton<IViewRoute, LiveTvViewRoute>();
        services.AddSingleton<IViewRoute, LiveTvGuideViewRoute>();
        services.AddSingleton<IViewRoute, LiveTvChannelsViewRoute>();
        services.AddSingleton<IViewRoute, ChannelEditorViewRoute>();
        services.AddSingleton<IViewRoute, ChannelScheduleViewRoute>();
        services.AddSingleton<IViewRoute, LinkViewRoute>();
        services.AddSingleton<IViewRoute, AboutViewRoute>();
        services.AddSingleton<IViewRoute, SettingsViewRoute>();
        services.AddSingleton<IViewRoute, SettingsAccountViewRoute>();
        services.AddSingleton<IViewRoute, SettingsSectionsViewRoute>();
        services.AddSingleton<IViewRoute, SettingsPlaybackViewRoute>();
        services.AddSingleton<IViewRoute, SettingsLanguagesViewRoute>();
        services.AddSingleton<IViewRoute, SettingsNotificationsViewRoute>();
        services.AddSingleton<IViewRoute, SettingsAppearanceViewRoute>();
        services.AddSingleton<IViewRoute, SettingsHomeViewRoute>();
        services.AddSingleton<IViewRoute, SettingsSidebarViewRoute>();
        services.AddSingleton<IViewRoute, SettingsDevicesViewRoute>();
        services.AddSingleton<IViewRoute, SettingsApiKeysViewRoute>();
        services.AddSingleton<IViewRoute, SettingsSelfImportViewRoute>();
        services.AddBuiltInSettingsTab<SettingsYouTubeViewRoute>(SettingsYouTubeViewRoute.Key);
        services.AddSingleton<IViewRoute, SettingsBlockedViewRoute>();
        services.AddSingleton<IViewRoute, SettingsExportViewRoute>();
        services.AddSingleton<YouTubeLibraryViewBuilder>();
        services.AddSingleton(new BuiltInLibraryView(YouTubeLibraryViewBuilder.Covers, typeof(YouTubeLibraryViewBuilder)));
        services.AddFeedViews();
        return services;
    }
}
