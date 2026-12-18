using Snugshelf.Core.Catalogue;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Social;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Social;

/// <summary>
/// Blocking users (VIEWS.md 8.2): refusals, idempotence, the list, the event, and that a blocked user's reviews,
/// recommendations and recommendation notifications are hidden for the blocker only until the unblock. Both providers.
/// </summary>
public sealed class UserBlockTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> BlockAsync(ItemHost host, Guid blocker, Guid blocked) =>
        host.SendAsync(HttpMethod.Put, $"/users/me/blocks/{blocked}", userId: blocker);

    private static Task<HttpResponseMessage> UnblockAsync(ItemHost host, Guid blocker, Guid blocked) =>
        host.SendAsync(HttpMethod.Delete, $"/users/me/blocks/{blocked}", userId: blocker);

    private static async Task<List<BlockedUserView>> BlocksAsync(ItemHost host, Guid user) =>
        await host.ReadAsync<List<BlockedUserView>>(await host.SendAsync(HttpMethod.Get, "/users/me/blocks", userId: user));

    private static async Task<SseReader> EventsAsync(ItemHost host, Guid user)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Authorization = TestAuth.User(user);
        var response = await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reader = new SseReader(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal("connected", (await reader.ReadAsync(Ct)).Comment);
        return reader;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Blocking_refuses_self_and_unknown_users_is_idempotent_and_lists_until_the_unblock(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var anna = await host.AddUserAsync();
        var ben = await host.AddUserAsync();
        using var events = await EventsAsync(host, anna);

        var self = await BlockAsync(host, anna, anna);
        var unknown = await BlockAsync(host, anna, Guid.NewGuid());
        Assert.Equal((HttpStatusCode.BadRequest, "social.block_self"), (self.StatusCode, await ItemHost.CodeAsync(self)));
        Assert.Equal((HttpStatusCode.NotFound, "social.block_unknown_user"), (unknown.StatusCode, await ItemHost.CodeAsync(unknown)));

        Assert.Equal(HttpStatusCode.NoContent, (await BlockAsync(host, anna, ben)).StatusCode);
        var blocked = await events.ReadEventAsync(Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await BlockAsync(host, anna, ben)).StatusCode);

        Assert.Equal("user-blocks", blocked.Event);
        var data = JsonDocument.Parse(blocked.Data!).RootElement;
        Assert.Equal((ben.ToString("D"), true), (data.GetProperty("userId").GetString(), data.GetProperty("blocked").GetBoolean()));
        var listed = Assert.Single(await BlocksAsync(host, anna));
        Assert.Equal((ben, await SocialSeed.NameAsync(host, ben), (string?)null), (listed.User.Id, listed.User.Name, listed.User.AvatarUrl));
        Assert.Empty(await BlocksAsync(host, ben));
        await using (var db = await host.ContextAsync())
            Assert.Equal(listed.CreatedAt, (await db.UserBlocks.SingleAsync(Ct)).CreatedAt);

        Assert.Equal(HttpStatusCode.NoContent, (await UnblockAsync(host, anna, ben)).StatusCode);
        var unblocked = await events.ReadEventAsync(Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await UnblockAsync(host, anna, ben)).StatusCode);
        Assert.Equal("user-blocks", unblocked.Event);
        Assert.False(JsonDocument.Parse(unblocked.Data!).RootElement.GetProperty("blocked").GetBoolean());
        Assert.Empty(await BlocksAsync(host, anna));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_blocked_users_reviews_are_hidden_for_the_blocker_only_until_the_unblock(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await SocialSeed.MovieAsync(host, library.Id, "Heat", "949");
        var anna = await BrowseSeed.UserAsync(host, library.Id);
        var ben = await BrowseSeed.UserAsync(host, library.Id);
        var carl = await BrowseSeed.UserAsync(host, library.Id);
        await SocialSeed.ReviewAsync(host, heat.Id, anna, "By Anna.");
        var bens = await SocialSeed.ReviewAsync(host, heat.Id, ben, "By Ben.");

        Assert.Equal(HttpStatusCode.NoContent, (await BlockAsync(host, carl, ben)).StatusCode);

        Assert.Equal(["By Anna."], (await SocialSeed.ReviewsAsync(host, heat.Id, carl)).Items.Select(r => r.Text));
        Assert.Equal(["By Ben.", "By Anna."], (await SocialSeed.ReviewsAsync(host, heat.Id, ben)).Items.Select(r => r.Text));
        Assert.Equal(["By Ben.", "By Anna."], (await SocialSeed.ReviewsAsync(host, heat.Id, anna)).Items.Select(r => r.Text));
        var report = await host.SendAsync(HttpMethod.Post, $"/reviews/{bens.Id}/report", userId: carl);
        Assert.Equal((HttpStatusCode.NotFound, "review.not_found"), (report.StatusCode, await ItemHost.CodeAsync(report)));

        Assert.Equal(HttpStatusCode.NoContent, (await UnblockAsync(host, carl, ben)).StatusCode);
        Assert.Equal(["By Ben.", "By Anna."], (await SocialSeed.ReviewsAsync(host, heat.Id, carl)).Items.Select(r => r.Text));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_blocked_senders_recommendations_and_their_notifications_are_hidden_and_new_ones_notify_nobody(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await SocialSeed.MovieAsync(host, library.Id, "Heat", "949");
        var ronin = await SocialSeed.MovieAsync(host, library.Id, "Ronin", "8195");
        var alien = await SocialSeed.MovieAsync(host, library.Id, "Alien", "348");
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var friend = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);
        var before = await SocialSeed.RecommendAsync(host, sender, heat.Id, reader, "Before the block.");
        var fromFriend = await SocialSeed.RecommendAsync(host, friend, alien.Id, reader);
        Assert.Equal(2, (await SocialSeed.NotificationsAsync(host, reader)).Unread);

        Assert.Equal(HttpStatusCode.NoContent, (await BlockAsync(host, reader, sender)).StatusCode);
        var during = await SocialSeed.RecommendAsync(host, sender, ronin.Id, reader);

        Assert.Equal([fromFriend], (await SocialSeed.RecommendationsAsync(host, reader)).Select(r => r.Id));
        Assert.Equal([fromFriend], (await SocialSeed.RecommendationsAsync(host, reader, $"?libraryId={library.Id}")).Select(r => r.Id));
        var hidden = await SocialSeed.NotificationsAsync(host, reader);
        Assert.Equal(1, hidden.Unread);
        Assert.Equal([friend.ToString("D")], hidden.Items.Select(n => n.Details[RecommendationDetailKeys.FromUserId]));
        await using (var db = await host.ContextAsync())
        {
            Assert.True(await db.Recommendations.AnyAsync(r => r.Id == during && r.FromUserId == sender && r.ToUserId == reader, Ct));
            Assert.False(await db.UserNotifications.AnyAsync(n => n.UserId == reader && n.DedupeKey == RecommendationService.DedupeKey(during), Ct));
        }
        var senderView = await SocialSeed.RecommendationsAsync(host, sender);
        Assert.Empty(senderView);

        Assert.Equal(HttpStatusCode.NoContent, (await UnblockAsync(host, reader, sender)).StatusCode);

        Assert.Equal([during, fromFriend, before], (await SocialSeed.RecommendationsAsync(host, reader)).Select(r => r.Id));
        var shown = await SocialSeed.NotificationsAsync(host, reader);
        Assert.Equal(2, shown.Unread);
        Assert.Equal([friend.ToString("D"), sender.ToString("D")], shown.Items.Select(n => n.Details[RecommendationDetailKeys.FromUserId]));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Only_recommendation_notifications_of_the_blocked_sender_are_hidden(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await SocialSeed.MovieAsync(host, library.Id, "Heat", "949");
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);
        await SocialSeed.RecommendAsync(host, sender, heat.Id, reader);
        var publisher = host.Host.Services.GetRequiredService<INotificationPublisher>();
        Assert.True(await publisher.PublishAsync(new NotificationDraft(reader, NotificationKinds.RequestAvailable, "request:1:standard",
            TargetItemId: heat.Id, TargetLibraryId: null, TargetKind: DiscoverKind.Movie, TargetCatalogueId: TransitionalCatalogue.Tmdb("949"), TargetAgeRating: null), Ct));

        Assert.Equal(HttpStatusCode.NoContent, (await BlockAsync(host, reader, sender)).StatusCode);

        var page = await SocialSeed.NotificationsAsync(host, reader);
        Assert.Equal([NotificationKinds.RequestAvailable], page.Items.Select(n => n.Kind));
        Assert.Equal(1, page.Unread);
    }
}
