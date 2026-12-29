using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.YouTube;

/// <summary>A page of a library whose caller has an active link.</summary>
internal sealed record YouTubePageRequest(AddonViewRequest View, YouTubeLibraryView Library, YouTubeViewBudget Budget)
{
    public AddonViewer Viewer => View.Viewer;

    public Guid LibraryId => Library.LibraryId;

    public ViewDocument Document(string? title, params IReadOnlyList<ViewSection> sections) => View.Document(title ?? Library.Name, ViewKind.Page, sections);
}

/// <summary>
/// What every page of a YouTube library starts with (VIEWS.md 8.2, D164): a library the viewer does not see is <c>null</c>,
/// without an active link the page is one <c>emptyState</c>, else its lists share one <see cref="YouTubeViewBudget"/>.
/// </summary>
internal sealed class YouTubeLibraryPages(YouTubeLibraryService youTube, YouTubeSections sections, TimeProvider time)
{
    public async Task<ViewDocument?> BuildAsync(AddonViewRequest request, Guid? libraryId, Func<YouTubePageRequest, Task<ViewDocument?>> linked,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(linked);
        if (libraryId is not { } id)
            return null;
        using var budget = new YouTubeViewBudget(time, cancellationToken);
        if ((await youTube.LibraryAsync(request.Viewer, id, cancellationToken).ConfigureAwait(false)).Value is not { } library)
            return null;
        return library.State == YouTubeLink.Active
            ? await linked(new YouTubePageRequest(request, library, budget)).ConfigureAwait(false)
            : request.Document(library.Name, ViewKind.Page, [sections.LinkPrompt(request.Language, library)]);
    }
}

/// <summary><c>library/{id}</c>: the subscriptions with their bells, the new videos and the own playlists.</summary>
internal sealed class LibraryPageView(YouTubeLibraryPages pages, YouTubeLibraryService youTube, YouTubeSections sections) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return pages.BuildAsync(request, request.Id(), BuildAsync, cancellationToken);
    }

    private async Task<ViewDocument?> BuildAsync(YouTubePageRequest page)
    {
        var subscriptions = page.Budget.AskAsync(stop => youTube.SubscriptionsAsync(page.Viewer, page.LibraryId, stop));
        var feed = page.Budget.AskAsync(stop => youTube.FeedAsync(page.Viewer, page.LibraryId, null, YouTubeLibraryService.DefaultLimit, stop));
        var playlists = page.Budget.AskAsync(stop => youTube.PlaylistsAsync(page.Viewer, page.LibraryId, stop));
        await Task.WhenAll(subscriptions, feed, playlists).ConfigureAwait(false);
        return page.Document(null,
            sections.Subscriptions(page, await subscriptions.ConfigureAwait(false)),
            sections.Feed(page, null, await feed.ConfigureAwait(false)),
            sections.Playlists(page, await playlists.ConfigureAwait(false)));
    }
}

/// <summary><c>library/{libraryId}/videos</c>: the new videos from the cursor <c>before</c>.</summary>
internal sealed class VideosPageView(YouTubeLibraryPages pages, YouTubeLibraryService youTube, YouTubeSections sections) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return pages.BuildAsync(request, request.Id("libraryId"), async page =>
        {
            var before = request.QueryValue("before");
            var feed = await page.Budget.AskAsync(stop =>
                youTube.FeedAsync(page.Viewer, page.LibraryId, before, YouTubeLibraryService.DefaultLimit, stop)).ConfigureAwait(false);
            return page.Document(null, sections.Feed(page, before, feed));
        }, cancellationToken);
    }
}

/// <summary><c>library/{libraryId}/channel/{channelId}</c>: a page of a subscribed channel's uploads; <c>null</c> for any other channel.</summary>
internal sealed class ChannelPageView(YouTubeLibraryPages pages, YouTubeLibraryService youTube, YouTubeSections sections) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var channelId = request.Values["channelId"];
        if (!YouTubeIds.IsChannelId(channelId))
            return Task.FromResult<ViewDocument?>(null);
        return pages.BuildAsync(request, request.Id("libraryId"), async page =>
        {
            var token = request.QueryValue("page");
            var uploads = await page.Budget.AskAsync(stop => youTube.UploadsAsync(page.Viewer, page.LibraryId, channelId, token, stop)).ConfigureAwait(false);
            return uploads.Code == YouTubeErrors.NotSubscribed
                ? null
                : page.Document(uploads.Value?.Title, sections.Uploads(page, channelId, token, uploads));
        }, cancellationToken);
    }
}

/// <summary><c>library/{libraryId}/playlist/{playlistId}</c>: the entries of an own playlist; <c>null</c> for any other playlist.</summary>
internal sealed class PlaylistPageView(YouTubeLibraryPages pages, YouTubeLibraryService youTube, YouTubeSections sections) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var playlistId = request.Values["playlistId"];
        if (!YouTubeIds.IsPlaylistId(playlistId))
            return Task.FromResult<ViewDocument?>(null);
        return pages.BuildAsync(request, request.Id("libraryId"), async page =>
        {
            var playlist = await page.Budget.AskAsync(stop => youTube.PlaylistAsync(page.Viewer, page.LibraryId, playlistId, stop)).ConfigureAwait(false);
            return playlist.Code == YouTubeErrors.PlaylistNotFound
                ? null
                : page.Document(playlist.Value?.Title, sections.Entries(page, playlistId, playlist));
        }, cancellationToken);
    }
}
