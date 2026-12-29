using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.YouTube;

/// <summary>Library view, view routes and settings tab.</summary>
internal static class ViewsRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton<YouTubeSections>();
        builder.Services.AddSingleton<YouTubeLibraryPages>();

        builder.AddLibraryView<LibraryPageView>(YouTubeNames.LibraryType);
        builder.AddViewRoute<VideosPageView>(YouTubeNames.VideosRoute);
        builder.AddViewRoute<ChannelPageView>(YouTubeNames.ChannelRoute);
        builder.AddViewRoute<PlaylistPageView>(YouTubeNames.PlaylistRoute);
        builder.AddSettingsTab<SettingsTabView>(YouTubeNames.SettingsTab);
    }
}
