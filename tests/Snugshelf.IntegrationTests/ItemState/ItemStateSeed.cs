using System.Net;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.ItemState;

internal static class ItemStateSeed
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<Guid> UserWithAccessAsync(ItemHost host, Guid libraryId, object? restrictions = null)
    {
        var user = await host.AddUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { libraryId } })).StatusCode);
        if (restrictions is not null)
            Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{user}", restrictions)).StatusCode);
        return user;
    }

    public static async Task<(Guid LibraryId, Item Show, Item Season)> SeasonWithEpisodesAsync(ItemHost host, int episodes)
    {
        var library = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(library.Id, VideoKinds.Show, "Lang");
        var season = await host.AddItemAsync(library.Id, VideoKinds.Season, "Staffel 1", show.Id, index: 1);
        var now = DateTimeOffset.UtcNow;
        await using var db = await host.ContextAsync();
        for (var i = 1; i <= episodes; i++)
        {
            db.Items.Add(new Item
            {
                LibraryId = library.Id, ParentId = season.Id, Kind = VideoKinds.Episode, Title = $"E{i}", SortTitle = $"E{i}", IndexNumber = i,
                AddedAt = now, CreatedAt = now, UpdatedAt = now,
            });
        }
        await db.SaveChangesAsync(Ct);
        return (library.Id, show, season);
    }
}
