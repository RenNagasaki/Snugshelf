using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Social;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Social;

/// <summary>Reviews (D155 (f)): length limits, who writes, author and admin deletion, visibility through the item. Both providers.</summary>
public sealed class ReviewTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> SaveAsync(ItemHost host, Guid itemId, Guid user, string? text) =>
        host.SendAsync(HttpMethod.Put, $"/items/{itemId}/reviews/me", new { text }, user);

    private static async Task<ItemReviewList> ListAsync(ItemHost host, Guid itemId, Guid user) =>
        await host.ReadAsync<ItemReviewList>(await host.SendAsync(HttpMethod.Get, $"/items/{itemId}/reviews", userId: user));

    private static async Task<(ItemHost Host, Guid LibraryId, Item Movie)> StartAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = (await BrowseSeed.AddAsync(host, library.Id, new SeedItem("Heat", Year: 1995)))[0];
        return (host, library.Id, movie);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_text_holds_one_to_4000_characters_after_trimming(DatabaseKind kind)
    {
        var (host, libraryId, movie) = await StartAsync(kind, postgres);
        await using var _ = host;
        var user = await BrowseSeed.UserAsync(host, libraryId);

        foreach (var text in new[] { "", "   ", new string('a', 4001), null })
        {
            var refused = await SaveAsync(host, movie.Id, user, text);
            Assert.Equal((HttpStatusCode.BadRequest, "review.text_invalid"), (refused.StatusCode, await ItemHost.CodeAsync(refused)));
        }
        var full = await host.ReadAsync<ItemReviewView>(await SaveAsync(host, movie.Id, user, "  " + new string('b', 4000) + "  "));

        Assert.Equal(4000, full.Text.Length);
        await using var db = await host.ContextAsync();
        Assert.Equal(new string('b', 4000), (await db.ItemReviews.SingleAsync(Ct)).Text);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_save_replaces_the_own_review_and_the_list_is_newest_first_with_rating(DatabaseKind kind)
    {
        var (host, libraryId, movie) = await StartAsync(kind, postgres);
        await using var _ = host;
        var anna = await BrowseSeed.UserAsync(host, libraryId);
        var ben = await BrowseSeed.UserAsync(host, libraryId);
        await BrowseSeed.StateAsync(host, ben, movie.Id, rating: 80);

        var first = await host.ReadAsync<ItemReviewView>(await SaveAsync(host, movie.Id, anna, "Long but good."));
        await host.ReadAsync<ItemReviewView>(await SaveAsync(host, movie.Id, ben, "A classic."));
        var edited = await host.ReadAsync<ItemReviewView>(await SaveAsync(host, movie.Id, anna, "Long and great."));

        Assert.Equal(first.Id, edited.Id);
        Assert.Equal(first.CreatedAt, edited.CreatedAt);
        Assert.True(edited.UpdatedAt >= first.UpdatedAt);
        var list = await ListAsync(host, movie.Id, anna);
        Assert.True(list.CanWrite);
        Assert.Equal([(ben, "A classic.", (int?)80), (anna, "Long and great.", null)], list.Items.Select(r => (r.Author.Id, r.Text, r.Rating)));
        await using var db = await host.ContextAsync();
        var annaName = await db.Users.Where(u => u.Id == anna).Select(u => u.Name).SingleAsync(Ct);
        Assert.Equal(annaName, list.Items[1].Author.Name);
        Assert.Null(list.Items[1].Author.AvatarUrl);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Guests_and_disabled_users_read_but_do_not_write(DatabaseKind kind)
    {
        var (host, libraryId, movie) = await StartAsync(kind, postgres);
        await using var _ = host;
        var guest = await BrowseSeed.UserAsync(host, libraryId);
        var disabled = await BrowseSeed.UserAsync(host, libraryId);
        await using (var db = await host.ContextAsync())
        {
            (await db.Users.SingleAsync(u => u.Id == guest, Ct)).IsGuest = true;
            (await db.Users.SingleAsync(u => u.Id == disabled, Ct)).Disabled = true;
            await db.SaveChangesAsync(Ct);
        }

        var refused = await SaveAsync(host, movie.Id, guest, "Nice.");
        Assert.Equal((HttpStatusCode.Forbidden, "review.forbidden"), (refused.StatusCode, await ItemHost.CodeAsync(refused)));
        var list = await ListAsync(host, movie.Id, guest);
        Assert.False(list.CanWrite);
        Assert.Empty(list.Items);
        await using var check = await host.ContextAsync();
        Assert.False(await check.ItemReviews.AnyAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_author_deletes_the_own_review_and_admins_delete_any(DatabaseKind kind)
    {
        var (host, libraryId, movie) = await StartAsync(kind, postgres);
        await using var _ = host;
        var anna = await BrowseSeed.UserAsync(host, libraryId);
        var ben = await BrowseSeed.UserAsync(host, libraryId);
        await host.ReadAsync<ItemReviewView>(await SaveAsync(host, movie.Id, anna, "Mine."));
        var bens = await host.ReadAsync<ItemReviewView>(await SaveAsync(host, movie.Id, ben, "Ben's."));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}/reviews/me", userId: anna)).StatusCode);
        var again = await host.SendAsync(HttpMethod.Delete, $"/items/{movie.Id}/reviews/me", userId: anna);
        Assert.Equal((HttpStatusCode.NotFound, "review.not_found"), (again.StatusCode, await ItemHost.CodeAsync(again)));
        var byUser = await host.SendAsync(HttpMethod.Delete, $"/reviews/{bens.Id}", userId: anna);
        Assert.Equal(HttpStatusCode.Forbidden, byUser.StatusCode);
        Assert.Equal(["Ben's."], (await ListAsync(host, movie.Id, anna)).Items.Select(r => r.Text));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/reviews/{bens.Id}")).StatusCode);
        var gone = await host.SendAsync(HttpMethod.Delete, $"/reviews/{bens.Id}");
        Assert.Equal((HttpStatusCode.NotFound, "review.not_found"), (gone.StatusCode, await ItemHost.CodeAsync(gone)));
        Assert.Empty((await ListAsync(host, movie.Id, anna)).Items);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reviews_follow_the_visibility_of_the_item_and_only_movies_and_shows_have_them(DatabaseKind kind)
    {
        var (host, libraryId, movie) = await StartAsync(kind, postgres);
        await using var _ = host;
        var reader = await BrowseSeed.UserAsync(host, libraryId);
        var outsider = await host.AddUserAsync();
        await host.ReadAsync<ItemReviewView>(await SaveAsync(host, movie.Id, reader, "Seen it."));
        var shows = await host.CreateLibraryAsync("Shows", ItemHost.Shows, host.Folder("shows"));
        var show = await host.AddItemAsync(shows.Id, VideoKinds.Show, "Dark");
        var season = await host.AddItemAsync(shows.Id, VideoKinds.Season, "Season 1", show.Id, index: 1);

        foreach (var response in new[]
                 {
                     await host.SendAsync(HttpMethod.Get, $"/items/{movie.Id}/reviews", userId: outsider),
                     await SaveAsync(host, movie.Id, outsider, "Sneaky."),
                     await host.SendAsync(HttpMethod.Get, $"/items/{Guid.NewGuid()}/reviews", userId: reader),
                 })
            Assert.Equal((HttpStatusCode.NotFound, "item.not_found"), (response.StatusCode, await ItemHost.CodeAsync(response)));
        var seasonReview = await host.SendAsync(HttpMethod.Put, $"/items/{season.Id}/reviews/me", new { text = "Season." });
        Assert.Equal((HttpStatusCode.BadRequest, "review.kind_unsupported"), (seasonReview.StatusCode, await ItemHost.CodeAsync(seasonReview)));
        var showReview = await host.ReadAsync<ItemReviewView>(await host.SendAsync(HttpMethod.Put, $"/items/{show.Id}/reviews/me", new { text = "Show." }));
        Assert.Equal(host.AdminId, showReview.Author.Id);
        await using var db = await host.ContextAsync();
        Assert.Equal(2, await db.ItemReviews.CountAsync(Ct));
    }
}
