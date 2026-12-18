using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Notifications;
using Snugshelf.Data.Social;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;

namespace Snugshelf.IntegrationTests.Social;

/// <summary>
/// Recommendations (D155 (g)): recipients limited to users who can see the title, per-recipient results, duplicates,
/// note limit, the notification, dismiss, the library filter and that a recommendation from the shelf hides without access. Both providers.
/// </summary>
public sealed class RecommendationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string MatrixJson = """
        {"adult": false, "id": 603, "title": "The Matrix", "original_language": "en", "release_date": "1999-03-31", "poster_path": "/poster.jpg",
         "release_dates": {"results": [{"iso_3166_1": "US", "release_dates": [{"certification": "PG-13", "type": 3}]}]}}
        """;

    private static async Task<Item> MovieAsync(ItemHost host, Guid libraryId, string title, string? tmdbId, int? ageRating = null)
    {
        var item = (await BrowseSeed.AddAsync(host, libraryId, new SeedItem(title, AgeRating: ageRating)))[0];
        if (tmdbId is not null)
        {
            await using var db = await host.ContextAsync();
            db.ExternalIds.Add(new ExternalId { ItemId = item.Id, Provider = "tmdb", Value = tmdbId });
            await db.SaveChangesAsync(Ct);
        }
        return item;
    }

    private static async Task ChangeUserAsync(ItemHost host, Guid userId, Action<User> change)
    {
        await using (var db = await host.ContextAsync())
        {
            change(await db.Users.SingleAsync(u => u.Id == userId, Ct));
            await db.SaveChangesAsync(Ct);
        }
        host.Host.Services.GetRequiredService<IItemVisibilityCache>().InvalidateUser(userId);
    }

    private static async Task<List<Guid>> ByNameKeyAsync(ItemHost host, params Guid[] userIds)
    {
        await using var db = await host.ContextAsync();
        var keys = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.NameKey, Ct);
        return [.. userIds.OrderBy(id => keys[id], StringComparer.Ordinal)];
    }

    private static async Task<List<Guid>> RecipientsAsync(ItemHost host, Guid sender, string query) =>
        [.. (await host.ReadAsync<List<RecommendationRecipientView>>(await host.SendAsync(HttpMethod.Get, "/recommendations/recipients?" + query, userId: sender)))
            .Select(r => r.User.Id)];

    private static async Task<RecommendationSendView> SendAsync(ItemHost host, Guid sender, object body) =>
        await host.ReadAsync<RecommendationSendView>(await host.SendAsync(HttpMethod.Post, "/recommendations", body, sender));

    private static async Task<List<RecommendationView>> ListAsync(ItemHost host, Guid user, string query = "") =>
        await host.ReadAsync<List<RecommendationView>>(await host.SendAsync(HttpMethod.Get, "/recommendations" + query, userId: user));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Recipients_of_a_library_item_need_library_access_and_the_age_rating(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await MovieAsync(host, library.Id, "Heat", "949", ageRating: 16);
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);
        var outsider = await host.AddUserAsync();
        var young = await BrowseSeed.UserAsync(host, library.Id);
        var disabled = await BrowseSeed.UserAsync(host, library.Id);
        await ChangeUserAsync(host, young, u => u.MaxAge = 12);
        await ChangeUserAsync(host, disabled, u => u.Disabled = true);

        var recipients = await RecipientsAsync(host, sender, $"itemId={heat.Id}");

        Assert.Equal(await ByNameKeyAsync(host, host.AdminId, reader), recipients);
        var result = await SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader, outsider, young, disabled, sender } });
        Assert.Equal([(reader, (string?)null), (outsider, "recommendation.recipient_invalid"), (young, "recommendation.recipient_invalid"),
            (disabled, "recommendation.recipient_invalid"), (sender, "recommendation.recipient_invalid")], result.Results.Select(r => (r.UserId, r.Code)));
        await using var db = await host.ContextAsync();
        var row = await db.Recommendations.SingleAsync(Ct);
        Assert.Equal((sender, reader, DiscoverKind.Movie, "949", (int?)16, true), (row.FromUserId, row.ToUserId, row.Kind, row.CatalogueKey, row.AgeRating, row.FromShelf));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Recipients_of_a_discover_title_follow_only_its_age_rating(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", MatrixJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var sender = await host.AddUserAsync();
        var twelve = await host.AddUserAsync();
        var six = await host.AddUserAsync();
        await ChangeUserAsync(host, twelve, u => u.MaxAge = 12);
        await ChangeUserAsync(host, six, u => u.MaxAge = 6);

        Assert.Equal(await ByNameKeyAsync(host, host.AdminId, twelve), await RecipientsAsync(host, sender, "kind=movie&catalogueId=tmdb:603"));
        Assert.Equal(await ByNameKeyAsync(host, host.AdminId, twelve), await RecipientsAsync(host, sender, "kind=movie&catalogueId=tmdb%3A603"));

        var result = await SendAsync(host, sender, new { kind = "movie", catalogueId = "tmdb:603", userIds = new[] { twelve, six }, note = "  Watch it.  " });
        Assert.Equal([(twelve, (string?)null), (six, "recommendation.recipient_invalid")], result.Results.Select(r => (r.UserId, r.Code)));
        await using var db = await host.ContextAsync();
        var row = await db.Recommendations.SingleAsync(Ct);
        Assert.Equal(("tmdb", "603", (int?)12, "Watch it.", false), (row.CatalogueProvider, row.CatalogueKey, row.AgeRating, row.Note, row.FromShelf));
        var listed = Assert.Single(await ListAsync(host, twelve));
        Assert.Null(listed.Item);
        Assert.Equal(("tmdb:603", "The Matrix", (Guid?)null), (listed.CatalogueId.ToString(), listed.Title!.Title, listed.Title.ItemId));
        var wire = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/recommendations", userId: twelve)).Content.ReadAsStringAsync(Ct))!.AsArray();
        Assert.Equal(("movie", "tmdb:603"), (wire[0]!["kind"]!.GetValue<string>(), wire[0]!["catalogueId"]!.GetValue<string>()));
        var notification = Assert.Single((await host.ReadAsync<NotificationPage>(await host.SendAsync(HttpMethod.Get, "/notifications", userId: twelve))).Items);
        Assert.Equal(("recommendation", "tmdb:603", (Guid?)null), (notification.Kind, notification.Target.CatalogueId?.ToString(), notification.Target.ItemId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_library_item_is_recommended_and_listed_by_its_catalogue_id(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", MatrixJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var matrix = await MovieAsync(host, library.Id, "The Matrix", "603");
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);

        Assert.Null(Assert.Single((await SendAsync(host, sender, new { itemId = matrix.Id, userIds = new[] { reader } })).Results).Code);
        var byCatalogue = await host.ReadAsync<List<RecommendationRecipientView>>(
            await host.SendAsync(HttpMethod.Get, "/recommendations/recipients?kind=movie&catalogueId=tmdb:603", userId: sender));

        await using var db = await host.ContextAsync();
        var row = await db.Recommendations.SingleAsync(Ct);
        Assert.Equal((DiscoverKind.Movie, "tmdb", "603", true), (row.Kind, row.CatalogueProvider, row.CatalogueKey, row.FromShelf));
        Assert.True(byCatalogue.Single(r => r.User.Id == reader).AlreadyRecommended);
        var listed = Assert.Single(await ListAsync(host, reader));
        Assert.Equal(("tmdb:603", matrix.Id), (listed.CatalogueId.ToString(), listed.Item!.Id));
        var duplicate = Assert.Single((await SendAsync(host, sender, new { kind = "movie", catalogueId = "tmdb:603", userIds = new[] { reader } })).Results);
        Assert.Equal("recommendation.duplicate", duplicate.Code);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Invalid_catalogue_ids_answer_400_and_an_unserved_provider_404(DatabaseKind kind)
    {
        var web = new FakeWeb().Json("/3/movie/603", MatrixJson);
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var sender = await host.AddUserAsync();
        var reader = await host.AddUserAsync();

        var cases = new (string CatalogueId, HttpStatusCode Status, string Code)[]
        {
            ("tmdb:abc", HttpStatusCode.BadRequest, "discover.id_invalid"),
            ("603", HttpStatusCode.BadRequest, "discover.id_invalid"),
            ("tmdb:", HttpStatusCode.BadRequest, "discover.id_invalid"),
            ("tmdb:0603", HttpStatusCode.BadRequest, "discover.id_invalid"),
            ("TMDB:603", HttpStatusCode.BadRequest, "discover.id_invalid"),
            ("tmdb:6 03", HttpStatusCode.BadRequest, "discover.id_invalid"),
            ("other:603", HttpStatusCode.NotFound, "discover.not_found"),
        };
        foreach (var (catalogueId, status, code) in cases)
        {
            var sent = await host.SendAsync(HttpMethod.Post, "/recommendations", new { kind = "movie", catalogueId, userIds = new[] { reader } }, sender);
            Assert.Equal((catalogueId, status, code), (catalogueId, sent.StatusCode, await ItemHost.CodeAsync(sent)));
            var listed = await host.SendAsync(HttpMethod.Get, $"/recommendations/recipients?kind=movie&catalogueId={Uri.EscapeDataString(catalogueId)}", userId: sender);
            Assert.Equal((catalogueId, status, code), (catalogueId, listed.StatusCode, await ItemHost.CodeAsync(listed)));
        }
        var noKind = await host.SendAsync(HttpMethod.Get, "/recommendations/recipients?catalogueId=tmdb:603", userId: sender);
        Assert.Equal((HttpStatusCode.BadRequest, "discover.id_invalid"), (noKind.StatusCode, await ItemHost.CodeAsync(noKind)));
        Assert.Equal(0, web.Calls);
        await using var db = await host.ContextAsync();
        Assert.Equal(0, await db.Recommendations.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_database_allows_one_open_recommendation_per_users_kind_and_catalogue_id(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var sender = await host.AddUserAsync();
        var reader = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var t0 = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        Recommendation Row(Guid to, DiscoverKind titleKind, string provider, string key, DateTimeOffset? dismissedAt = null) => new()
        {
            FromUserId = sender, ToUserId = to, Kind = titleKind, CatalogueProvider = provider, CatalogueKey = key, CreatedAt = t0, DismissedAt = dismissedAt,
        };

        await using (var db = await host.ContextAsync())
        {
            db.Recommendations.AddRange(
                Row(reader, DiscoverKind.Movie, "tmdb", "603", dismissedAt: t0),
                Row(reader, DiscoverKind.Movie, "tmdb", "603"),
                Row(reader, DiscoverKind.Show, "tmdb", "603"),
                Row(reader, DiscoverKind.Movie, "other", "603"),
                Row(reader, DiscoverKind.Movie, "tmdb", "604"),
                Row(other, DiscoverKind.Movie, "tmdb", "603"));
            await db.SaveChangesAsync(Ct);
        }
        await using (var db = await host.ContextAsync())
        {
            db.Recommendations.Add(Row(reader, DiscoverKind.Movie, "tmdb", "603"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }

        await using var check = await host.ContextAsync();
        Assert.Equal(6, await check.Recommendations.CountAsync(Ct));
        Assert.Equal(1, await check.Recommendations.CountAsync(r => r.ToUserId == reader && r.Kind == DiscoverKind.Movie && r.CatalogueProvider == "tmdb"
            && r.CatalogueKey == "603" && r.DismissedAt == null, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_open_recommendation_refuses_a_duplicate_until_it_is_dismissed(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await MovieAsync(host, library.Id, "Heat", "949");
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);
        var other = await BrowseSeed.UserAsync(host, library.Id);

        var first = Assert.Single((await SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader } })).Results);
        Assert.True((await host.ReadAsync<List<RecommendationRecipientView>>(
            await host.SendAsync(HttpMethod.Get, $"/recommendations/recipients?itemId={heat.Id}", userId: sender))).Single(r => r.User.Id == reader).AlreadyRecommended);
        var again = await SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader, other, reader } });
        Assert.Equal([(reader, "recommendation.duplicate"), (other, (string?)null)], again.Results.Select(r => (r.UserId, r.Code)));

        var foreign = await host.SendAsync(HttpMethod.Post, $"/recommendations/{first.RecommendationId}/dismiss", userId: other);
        Assert.Equal((HttpStatusCode.NotFound, "recommendation.not_found"), (foreign.StatusCode, await ItemHost.CodeAsync(foreign)));
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Post, $"/recommendations/{first.RecommendationId}/dismiss", userId: reader)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Post, $"/recommendations/{first.RecommendationId}/dismiss", userId: reader)).StatusCode);
        Assert.Empty(await ListAsync(host, reader));

        var resent = Assert.Single((await SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader } })).Results);
        Assert.Null(resent.Code);
        Assert.Equal([resent.RecommendationId!.Value], (await ListAsync(host, reader)).Select(r => r.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Parallel_sends_of_the_same_title_create_one_row(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await MovieAsync(host, library.Id, "Heat", "949");
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader } }), Ct)));

        var codes = results.Select(r => Assert.Single(r.Results).Code).ToList();
        Assert.Equal(1, codes.Count(c => c is null));
        Assert.All(codes.Where(c => c is not null), c => Assert.Equal("recommendation.duplicate", c));
        await using var db = await host.ContextAsync();
        Assert.Equal(1, await db.Recommendations.CountAsync(Ct));
        Assert.Equal(1, await db.UserNotifications.CountAsync(n => n.UserId == reader, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Bad_requests_are_refused_with_their_code(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await MovieAsync(host, library.Id, "Heat", "949");
        var homeVideo = await MovieAsync(host, library.Id, "Home video", null);
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);

        var cases = new (object Body, HttpStatusCode Status, string Code)[]
        {
            (new { itemId = homeVideo.Id, userIds = new[] { reader } }, HttpStatusCode.BadRequest, "recommendation.no_tmdb_id"),
            (new { itemId = heat.Id, userIds = Array.Empty<Guid>() }, HttpStatusCode.BadRequest, "recommendation.targets_invalid"),
            (new { itemId = heat.Id, userIds = Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()).ToArray() }, HttpStatusCode.BadRequest, "recommendation.targets_invalid"),
            (new { itemId = heat.Id, userIds = new[] { reader }, note = new string('n', 501) }, HttpStatusCode.BadRequest, "recommendation.note_invalid"),
            (new { itemId = Guid.NewGuid(), userIds = new[] { reader } }, HttpStatusCode.NotFound, "item.not_found"),
            (new { kind = "episode", catalogueId = "tmdb:1", userIds = new[] { reader } }, HttpStatusCode.BadRequest, "discover.id_invalid"),
            (new { userIds = new[] { reader } }, HttpStatusCode.BadRequest, "request.invalid"),
        };
        foreach (var (body, status, code) in cases)
        {
            var response = await host.SendAsync(HttpMethod.Post, "/recommendations", body, sender);
            Assert.Equal((status, code), (response.StatusCode, await ItemHost.CodeAsync(response)));
        }
        var noTmdb = await host.SendAsync(HttpMethod.Get, $"/recommendations/recipients?itemId={homeVideo.Id}", userId: sender);
        Assert.Equal((HttpStatusCode.BadRequest, "recommendation.no_tmdb_id"), (noTmdb.StatusCode, await ItemHost.CodeAsync(noTmdb)));
        var longest = Assert.Single((await SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader }, note = new string('n', 500) })).Results);
        Assert.Null(longest.Code);
        await using var db = await host.ContextAsync();
        Assert.Equal(500, (await db.Recommendations.SingleAsync(Ct)).Note!.Length);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_recipient_is_notified_with_title_sender_and_note(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await MovieAsync(host, library.Id, "Heat", "949");
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);
        var other = await BrowseSeed.UserAsync(host, library.Id);

        var sent = await SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader, other }, note = "Long but worth it." });

        await using var db = await host.ContextAsync();
        var senderName = await db.Users.Where(u => u.Id == sender).Select(u => u.Name).SingleAsync(Ct);
        foreach (var result in sent.Results)
        {
            var page = await host.ReadAsync<NotificationPage>(await host.SendAsync(HttpMethod.Get, "/notifications", userId: result.UserId));
            var entry = Assert.Single(page.Items);
            Assert.Equal(("recommendation", "Heat", heat.Id, "949"), (entry.Kind, entry.Title, entry.Target.ItemId, entry.Target.CatalogueId?.Key));
            Assert.Equal((sender.ToString("D"), senderName, "Long but worth it.", result.RecommendationId!.Value.ToString("D")),
                (entry.Details["fromUserId"], entry.Details["fromName"], entry.Details["note"], entry.Details["recommendationId"]));
            Assert.Equal(1, page.Unread);
        }
        Assert.Equal(sent.Results.Select(r => $"rec:{r.RecommendationId:D}").Order(),
            (await db.UserNotifications.Select(n => n.DedupeKey).ToListAsync(Ct)).Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_library_filter_returns_only_titles_in_that_library(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var classics = await host.CreateLibraryAsync("Classics", ItemHost.Movies, host.Folder("classics"));
        var heat = await MovieAsync(host, movies.Id, "Heat", "949");
        var casablanca = await MovieAsync(host, classics.Id, "Casablanca", "289");
        var sender = await BrowseSeed.UserAsync(host, movies.Id, classics.Id);
        var reader = await BrowseSeed.UserAsync(host, movies.Id, classics.Id);
        await SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader } });
        await SendAsync(host, sender, new { itemId = casablanca.Id, userIds = new[] { reader } });

        var all = await ListAsync(host, reader);
        var filtered = await ListAsync(host, reader, $"?libraryId={classics.Id}");

        Assert.Equal([casablanca.Id, heat.Id], all.Select(r => r.Item!.Id));
        Assert.Equal(sender, all[0].From.Id);
        Assert.Equal([casablanca.Id], filtered.Select(r => r.Item!.Id));
        Assert.Equal("Casablanca", filtered[0].Item!.Title);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_recommendation_from_the_shelf_is_hidden_while_the_recipient_has_no_access(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var heat = await MovieAsync(host, library.Id, "Heat", "949", ageRating: 16);
        var sender = await BrowseSeed.UserAsync(host, library.Id);
        var reader = await BrowseSeed.UserAsync(host, library.Id);
        await SendAsync(host, sender, new { itemId = heat.Id, userIds = new[] { reader } });
        Assert.Equal(heat.Id, Assert.Single(await ListAsync(host, reader)).Item!.Id);

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{reader}/libraries", new { libraryIds = Array.Empty<Guid>() })).StatusCode);
        Assert.Empty(await ListAsync(host, reader));
        var notifications = await host.ReadAsync<NotificationPage>(await host.SendAsync(HttpMethod.Get, "/notifications", userId: reader));
        Assert.Equal((0, 0), (notifications.Items.Count, notifications.Unread));

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Put, $"/users/{reader}/libraries", new { libraryIds = new[] { library.Id } })).StatusCode);
        Assert.Equal(heat.Id, Assert.Single(await ListAsync(host, reader)).Item!.Id);
        notifications = await host.ReadAsync<NotificationPage>(await host.SendAsync(HttpMethod.Get, "/notifications", userId: reader));
        Assert.Equal((1, 1), (notifications.Items.Count, notifications.Unread));
    }
}
