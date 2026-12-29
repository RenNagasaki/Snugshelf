using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.YouTube;

/// <summary>Live data and the library operations.</summary>
internal static class LibraryRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton<YouTubeLiveData>();
        builder.Services.AddSingleton<YouTubeLibraryService>();

        builder.HandleLegacy(YouTubeOperations.GetYouTubeLibrary, LibraryHandlers.GetLibraryAsync);
        builder.HandleLegacy(YouTubeOperations.ListYouTubeSubscriptions, LibraryHandlers.ListSubscriptionsAsync);
        builder.HandleLegacy(YouTubeOperations.SetYouTubeChannelBell, LibraryHandlers.SetBellAsync);
        builder.HandleLegacy(YouTubeOperations.ListYouTubeChannelUploads, LibraryHandlers.ListChannelUploadsAsync);
        builder.HandleLegacy(YouTubeOperations.ListYouTubeVideos, LibraryHandlers.ListVideosAsync);
        builder.HandleLegacy(YouTubeOperations.ListYouTubePlaylists, LibraryHandlers.ListPlaylistsAsync);
        builder.HandleLegacy(YouTubeOperations.GetYouTubePlaylist, LibraryHandlers.GetPlaylistAsync);
        builder.HandleLegacy(YouTubeOperations.GetYouTubeVideo, LibraryHandlers.GetVideoAsync);
        builder.HandleLegacy(YouTubeOperations.GetNextYouTubeVideo, LibraryHandlers.GetNextVideoAsync);
        builder.HandleLegacy(YouTubeOperations.SetYouTubeVideoState, LibraryHandlers.SetVideoStateAsync);
    }
}
