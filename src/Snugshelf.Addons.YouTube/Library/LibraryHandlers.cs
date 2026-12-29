using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.YouTube;

/// <summary>The operations below <c>/youtube/libraries/{libraryId}</c>.</summary>
internal static class LibraryHandlers
{
    public static async Task<AddonResult> GetLibraryAsync(AddonLegacyRequest request) =>
        (await Library(request).LibraryAsync(request.Viewer, LibraryId(request), request.RequestAborted).ConfigureAwait(false)).ToAddonResult();

    public static async Task<AddonResult> ListSubscriptionsAsync(AddonLegacyRequest request) =>
        (await Library(request).SubscriptionsAsync(request.Viewer, LibraryId(request), request.RequestAborted).ConfigureAwait(false)).ToAddonResult();

    public static async Task<AddonResult> SetBellAsync(AddonLegacyRequest request)
    {
        var input = await request.ReadJsonAsync<YouTubeBellInput>().ConfigureAwait(false);
        return YouTubeLinkedWrites.Answer(await Library(request)
            .SetBellAsync(request.Viewer, LibraryId(request), request.RouteValues["channelId"], input, request.RequestAborted).ConfigureAwait(false));
    }

    public static async Task<AddonResult> ListChannelUploadsAsync(AddonLegacyRequest request) =>
        (await Library(request).UploadsAsync(request.Viewer, LibraryId(request), request.RouteValues["channelId"], request.GetQuery("page"), request.RequestAborted)
            .ConfigureAwait(false)).ToAddonResult();

    public static async Task<AddonResult> ListVideosAsync(AddonLegacyRequest request) =>
        (await Library(request).FeedAsync(request.Viewer, LibraryId(request), request.GetQuery("before"), Number(request, "limit") ?? YouTubeLibraryService.DefaultLimit,
            request.RequestAborted).ConfigureAwait(false)).ToAddonResult();

    public static async Task<AddonResult> ListPlaylistsAsync(AddonLegacyRequest request) =>
        (await Library(request).PlaylistsAsync(request.Viewer, LibraryId(request), request.RequestAborted).ConfigureAwait(false)).ToAddonResult();

    public static async Task<AddonResult> GetPlaylistAsync(AddonLegacyRequest request) =>
        (await Library(request).PlaylistAsync(request.Viewer, LibraryId(request), request.RouteValues["playlistId"], request.RequestAborted).ConfigureAwait(false))
            .ToAddonResult();

    public static async Task<AddonResult> GetVideoAsync(AddonLegacyRequest request) =>
        (await Library(request).VideoAsync(request.Viewer, LibraryId(request), request.RouteValues["videoId"], request.GetQuery("from"), Number(request, "position"),
            request.RequestAborted).ConfigureAwait(false)).ToAddonResult();

    public static async Task<AddonResult> GetNextVideoAsync(AddonLegacyRequest request) =>
        (await Library(request).NextAsync(request.Viewer, LibraryId(request), request.RouteValues["videoId"], request.GetQuery("from"), Number(request, "position"),
            request.RequestAborted).ConfigureAwait(false)).ToAddonResult();

    public static async Task<AddonResult> SetVideoStateAsync(AddonLegacyRequest request)
    {
        var input = await request.ReadJsonAsync<YouTubeVideoStateInput>().ConfigureAwait(false);
        return YouTubeLinkedWrites.Answer(await Library(request)
            .SetStateAsync(request.Viewer, LibraryId(request), request.RouteValues["videoId"], input, request.RequestAborted).ConfigureAwait(false));
    }

    private static YouTubeLibraryService Library(AddonLegacyRequest request) => request.Services.GetRequiredService<YouTubeLibraryService>();

    private static Guid LibraryId(AddonLegacyRequest request) => Guid.Parse(request.RouteValues["libraryId"]);

    // The host has refused everything that is not a number.
    private static int? Number(AddonLegacyRequest request, string name) =>
        int.TryParse(request.GetQuery(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
