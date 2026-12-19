using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Notifications;
using Snugshelf.Data.Social;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Social;

/// <summary>Seeds and calls shared by the report and block tests.</summary>
internal static class SocialSeed
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<Item> MovieAsync(ItemHost host, Guid libraryId, string title, string tmdbId)
    {
        var item = (await BrowseSeed.AddAsync(host, libraryId, new SeedItem(title)))[0];
        await using var db = await host.ContextAsync();
        db.ExternalIds.Add(new ExternalId { ItemId = item.Id, Provider = "tmdb", Value = tmdbId });
        await db.SaveChangesAsync(Ct);
        return item;
    }

    public static async Task<ItemReviewView> ReviewAsync(ItemHost host, Guid itemId, Guid user, string text) =>
        await host.ReadAsync<ItemReviewView>(await host.SendAsync(HttpMethod.Put, $"/items/{itemId}/reviews/me", new { text }, user));

    public static async Task<ItemReviewList> ReviewsAsync(ItemHost host, Guid itemId, Guid user) =>
        await host.ReadAsync<ItemReviewList>(await host.SendAsync(HttpMethod.Get, $"/items/{itemId}/reviews", userId: user));

    /// <summary>Sends one recommendation and returns its id; the send must succeed.</summary>
    public static async Task<Guid> RecommendAsync(ItemHost host, Guid sender, Guid itemId, Guid recipient, string? note = null)
    {
        var sent = await host.ReadAsync<RecommendationSendView>(
            await host.SendAsync(HttpMethod.Post, "/recommendations", new { itemId, userIds = new[] { recipient }, note }, sender));
        var result = Assert.Single(sent.Results);
        Assert.Null(result.Code);
        return result.RecommendationId!.Value;
    }

    public static async Task<List<RecommendationView>> RecommendationsAsync(ItemHost host, Guid user, string query = "") =>
        await host.ReadAsync<List<RecommendationView>>(await host.SendAsync(HttpMethod.Get, "/recommendations" + query, userId: user));

    public static async Task<NotificationPage> NotificationsAsync(ItemHost host, Guid user) =>
        await host.ReadAsync<NotificationPage>(await host.SendAsync(HttpMethod.Get, "/notifications", userId: user));

    public static async Task<string> NameAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        return await db.Users.Where(u => u.Id == user).Select(u => u.Name).SingleAsync(Ct);
    }
}
