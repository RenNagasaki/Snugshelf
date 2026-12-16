using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Social;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.Metadata.Playlists;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.IntegrationTests.Views.Routes.Items;

/// <summary>
/// The sheets <c>item/{id}/recommend</c> and <c>item/{id}/review</c>, <c>person/{id}</c>, <c>playlists</c>,
/// <c>playlist/{id}</c>, <c>watchlist</c>, <c>favorites</c>, <c>keeps</c>, <c>history</c> and <c>notifications</c>
/// (VIEWS.md 8.2, plans T10 and T14) through the kit, with their content and the bindings to the entries' <c>view.actions</c>
/// over the public source operations. Both providers.
/// </summary>
public sealed class OwnListViewRouteTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject Section(JsonObject document, string id) =>
        Assert.Single(document["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == id)!.AsObject();

    private static JsonArray Items(JsonObject section) => section["data"]!["items"]!.AsArray();

    private static string? ActionUrl(JsonNode entry, string name) => entry["view"]?["actions"]?[name]?["url"]?.GetValue<string>();

    private static List<string> MoveBody(JsonNode entry, string name) =>
        [.. entry["view"]!["actions"]![name]!["body"]!["entryIds"]!.AsArray().Select(i => i!.GetValue<string>())];

    private static (string Operation, string Url) Source(JsonObject section) =>
        (section["data"]!["source"]!["operation"]!.GetValue<string>(), section["data"]!["source"]!["url"]!.GetValue<string>());

    /// <summary>The operation, method and URL binding of every call in <paramref name="template"/>, depth first.</summary>
    private static List<(string Operation, string Method, string Url)> Calls(JsonNode? template)
    {
        var calls = new List<(string, string, string)>();
        void Walk(JsonNode? node)
        {
            if (node is not JsonObject block)
                return;
            var action = block["action"];
            foreach (var call in action?["type"]?.GetValue<string>() == "toggle" ? [action["on"], action["off"]] : new[] { action })
            {
                if (call?["type"]?.GetValue<string>() == "call" && call["url"]?["$bind"] is { } bound)
                    calls.Add((call["operation"]!.GetValue<string>(), call["method"]!.GetValue<string>(), bound.GetValue<string>()));
            }
            foreach (var child in block["children"] as JsonArray ?? [])
                Walk(child);
            Walk(block["item"]);
        }
        Walk(template);
        return calls;
    }

    private static async Task<Item> TmdbMovieAsync(ViewScene scene, string title, string tmdbId)
    {
        var item = await SocialSeed.MovieAsync(scene.Host, scene.MoviesId, title, tmdbId);
        return item;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_recommend_sheet_lists_who_sees_the_title_and_submits_send_recommendation(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var movie = await TmdbMovieAsync(scene, "Dune", "438631");
        var friend = await BrowseSeed.UserAsync(scene.Host, scene.MoviesId);
        var outsider = await BrowseSeed.UserAsync(scene.Host, scene.HiddenId);

        var full = (await scene.Kit.AssertRouteAsync($"item/{movie.Id}/recommend", scene.User))[KitCatalogue.Full];

        Assert.Equal(("sheet", "Dune empfehlen"), (full["kind"]!.GetValue<string>(), full["title"]!.GetValue<string>()));
        var form = Section(full, "form")["block"]!;
        var recipients = form["children"]![0]!["props"]!["options"]!.AsArray();
        Assert.Equal(new[] { friend, scene.Host.AdminId }.Select(id => id.ToString()).Order(StringComparer.Ordinal),
            recipients.Select(o => o!["value"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(outsider.ToString(), full.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(("sendRecommendation", "POST", "/api/v1/recommendations"),
            (form["action"]!["operation"]!.GetValue<string>(), form["action"]!["method"]!.GetValue<string>(), form["action"]!["url"]!.GetValue<string>()));
        Assert.Equal(movie.Id.ToString(), form["props"]!["values"]!["itemId"]!.GetValue<string>());

        using var noTmdb = await scene.Kit.SendAsync($"item/{scene.Arrival.Id}/recommend", KitCatalogue.Full, scene.User.Auth);
        Assert.Equal(HttpStatusCode.NotFound, noTmdb.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_review_sheet_edits_the_own_review_and_offers_delete_only_when_one_exists(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var route = $"item/{scene.Arrival.Id}/review";

        var fresh = (await scene.Kit.AssertRouteAsync(route, scene.User))[KitCatalogue.Full];
        Assert.Equal(["rating", "text"], fresh["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
        Assert.Equal("Rezension schreiben", fresh["title"]!.GetValue<string>());

        await SocialSeed.ReviewAsync(scene.Host, scene.Arrival.Id, scene.User.Id, "Stark.");
        var edit = (await scene.Kit.AssertRouteAsync(route, scene.User))[KitCatalogue.Full];

        Assert.Equal(["rating", "text", "delete"], edit["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
        var text = Section(edit, "text")["block"]!;
        Assert.Equal("Stark.", text["props"]!["values"]!["text"]!.GetValue<string>());
        Assert.Equal(("saveOwnItemReview", "PUT", $"/api/v1/items/{scene.Arrival.Id}/reviews/me"),
            (text["action"]!["operation"]!.GetValue<string>(), text["action"]!["method"]!.GetValue<string>(), text["action"]!["url"]!.GetValue<string>()));
        var delete = Section(edit, "delete")["block"]!["action"]!;
        Assert.Equal(("deleteOwnItemReview", "DELETE"), (delete["operation"]!.GetValue<string>(), delete["method"]!.GetValue<string>()));
        Assert.True(delete["confirm"]!["destructive"]!.GetValue<bool>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_person_view_shows_the_header_and_the_library_titles(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        Guid personId;
        await using (var db = await scene.Host.ContextAsync())
        {
            var person = new Person { Name = "Amy Adams", NameKey = "AMY ADAMS" };
            db.People.Add(person);
            db.Credits.Add(new Credit { ItemId = scene.Arrival.Id, PersonId = person.Id, Kind = CreditKind.Actor, Role = "Louise", Order = 0 });
            db.Credits.Add(new Credit { ItemId = scene.Secret.Id, PersonId = person.Id, Kind = CreditKind.Actor, Role = "Secret", Order = 0 });
            await db.SaveChangesAsync(Ct);
            personId = person.Id;
        }

        var full = (await scene.Kit.AssertRouteAsync($"person/{personId}", scene.User))[KitCatalogue.Full];

        Assert.Equal("Amy Adams", full["title"]!.GetValue<string>());
        Assert.Equal("personHeader", Section(full, "header")["block"]!["type"]!.GetValue<string>());
        var titles = Section(full, "titles");
        Assert.Equal("posterGrid", titles["block"]!["type"]!.GetValue<string>());
        Assert.Equal([scene.Arrival.Id.ToString()], Items(titles).Select(e => e!["id"]!.GetValue<string>()));
        Assert.Contains($"personId={personId}", titles["data"]!["source"]!["url"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_playlist_views_list_play_reorder_and_take_out_entries(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var seeded = await BrowseSeed.AddAsync(scene.Host, scene.MoviesId, new SeedItem("Dune", Versions: [(1920, 1080)]), new SeedItem("Heat"));
        var (dune, heat) = (seeded[0], seeded[1]);
        var playlist = await scene.Host.ReadAsync<PlaylistView>(await scene.Host.SendAsync(HttpMethod.Post, "/playlists",
            new { name = "Abend", itemIds = new[] { scene.Arrival.Id, dune.Id, heat.Id } }, scene.User.Id), HttpStatusCode.Created);

        var list = (await scene.Kit.AssertRouteAsync("playlists", scene.User))[KitCatalogue.Full];
        var full = (await scene.Kit.AssertRouteAsync($"playlist/{playlist.Id}", scene.User))[KitCatalogue.Full];

        Assert.Equal(["Abend"], Items(Section(list, "playlists")).Select(e => e!["name"]!.GetValue<string>()));
        var play = Section(full, "actions")["block"]!["children"]![0]!["action"]!;
        Assert.Equal([scene.Arrival.Id.ToString(), dune.Id.ToString(), heat.Id.ToString()], play["params"]!["queue"]!.AsArray().Select(i => i!.GetValue<string>()));
        var entries = Section(full, "entries");
        Assert.Equal("sortableList", entries["block"]!["type"]!.GetValue<string>());
        Assert.Equal(("getPlaylist", $"/api/v1/playlists/{playlist.Id}"), Source(entries));
        Assert.Equal(
            [("reorderPlaylist", "PUT", "view.actions.moveUp.url"), ("reorderPlaylist", "PUT", "view.actions.moveDown.url"),
             ("removePlaylistEntry", "DELETE", "view.actions.remove.url")],
            Calls(entries["block"]!["item"]));
        var moves = entries["block"]!["item"]!["children"]!.AsArray().Skip(1).Take(2).Select(b => b!["action"]!["body"]!["entryIds"]!["$bind"]!.GetValue<string>());
        Assert.Equal(["view.actions.moveUp.body.entryIds", "view.actions.moveDown.body.entryIds"], moves);
        var ids = playlist.Entries.Select(e => e.EntryId.ToString()).ToList();
        Assert.Equal(ids.Select(id => $"/api/v1/playlists/{playlist.Id}/items/{id}"), Items(entries).Select(e => ActionUrl(e!, "remove")));
        var order = $"/api/v1/playlists/{playlist.Id}/order";
        Assert.Equal([(null, order), (order, order), (order, null)], Items(entries).Select(e => (ActionUrl(e!, "moveUp"), ActionUrl(e!, "moveDown"))));
        Assert.Equal([ids[1], ids[0], ids[2]], MoveBody(Items(entries)[1]!, "moveUp"));
        Assert.Equal([ids[0], ids[2], ids[1]], MoveBody(Items(entries)[1]!, "moveDown"));

        using (var moved = await scene.Host.SendAsync(HttpMethod.Put, $"/playlists/{playlist.Id}/order", new { entryIds = MoveBody(Items(entries)[0]!, "moveDown") }, scene.User.Id))
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var after = Section(await scene.Kit.GetAsync($"playlist/{playlist.Id}", KitCatalogue.Full, scene.User), "entries");
        Assert.Equal([dune.Id.ToString(), scene.Arrival.Id.ToString(), heat.Id.ToString()], Items(after).Select(e => e!["item"]!["id"]!.GetValue<string>()));
        Assert.Equal([ids[1], ids[2], ids[0]], MoveBody(Items(after)[2]!, "moveUp"));

        using var foreign = await scene.Kit.SendAsync($"playlist/{playlist.Id}", KitCatalogue.Full, scene.Admin.Auth);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Moves_of_a_playlist_longer_than_the_inline_page_carry_the_whole_order(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var seeded = await BrowseSeed.AddAsync(scene.Host, scene.MoviesId,
            [.. Enumerable.Range(1, ViewResolver.MaxInlineEntries).Select(i => new SeedItem($"Titel {i:D2}"))]);
        var playlist = await scene.Host.ReadAsync<PlaylistView>(await scene.Host.SendAsync(HttpMethod.Post, "/playlists",
            new { name = "Lang", itemIds = (Guid[])[scene.Arrival.Id, .. seeded.Select(s => s.Id)] }, scene.User.Id), HttpStatusCode.Created);
        var ids = playlist.Entries.Select(e => e.EntryId.ToString()).ToList();
        Assert.Equal(ViewResolver.MaxInlineEntries + 1, ids.Count);

        var entries = Items(Section(await scene.Kit.GetAsync($"playlist/{playlist.Id}", KitCatalogue.Full, scene.User), "entries"));

        Assert.Equal(ViewResolver.MaxInlineEntries, entries.Count);
        var last = entries[^1]!;
        var expected = ids.ToList();
        (expected[^2], expected[^1]) = (expected[^1], expected[^2]);
        Assert.Equal(expected, MoveBody(last, "moveDown"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_shelves_keeps_and_history_show_the_own_entries(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var dune = (await BrowseSeed.AddAsync(scene.Host, scene.MoviesId, new SeedItem("Dune")))[0];
        using (var favorite = await scene.Host.SendAsync(HttpMethod.Put, $"/items/{scene.Arrival.Id}/state", new { favorite = true }, scene.User.Id))
            Assert.Equal(HttpStatusCode.OK, favorite.StatusCode);
        using (var watchlist = await scene.Host.SendAsync(HttpMethod.Put, $"/items/{dune.Id}/state", new { watchlist = true }, scene.User.Id))
            Assert.Equal(HttpStatusCode.OK, watchlist.StatusCode);
        await using (var db = await scene.Host.ContextAsync())
        {
            db.KeepMarks.Add(new KeepMark { ItemId = dune.Id, UserId = scene.User.Id, CreatedAt = ViewScene.Start, ExpiresAt = ViewScene.Start.AddDays(3) });
            db.PlayEvents.Add(new PlayEvent { UserId = scene.User.Id, ItemId = scene.Arrival.Id, PlayedAt = ViewScene.Start.AddHours(-2), Origin = PlayOrigin.Session });
            await db.SaveChangesAsync(Ct);
        }

        var favorites = (await scene.Kit.AssertRouteAsync("favorites", scene.User))[KitCatalogue.Full];
        var shelf = (await scene.Kit.AssertRouteAsync("watchlist", scene.User))[KitCatalogue.Full];
        var keeps = (await scene.Kit.AssertRouteAsync("keeps", scene.User))[KitCatalogue.Full];
        var history = (await scene.Kit.AssertRouteAsync("history", scene.User))[KitCatalogue.Full];

        Assert.Equal([scene.Arrival.Id.ToString()], Items(Section(favorites, "items")).Select(e => e!["id"]!.GetValue<string>()));
        Assert.Equal([dune.Id.ToString()], Items(Section(shelf, "items")).Select(e => e!["id"]!.GetValue<string>()));
        var keepSection = Section(keeps, "keeps");
        Assert.Equal(("listMyKeeps", "/api/v1/users/me/keeps"), Source(keepSection));
        Assert.Equal([("unkeepItem", "DELETE", "view.actions.unkeep.url")], Calls(keepSection["block"]));
        var keep = Assert.Single(Items(keepSection))!;
        Assert.Equal(($"/api/v1/items/{dune.Id}/keep", "in 3 Tagen"), (ActionUrl(keep, "unkeep"), keep["labels"]!["expiresAt"]!.GetValue<string>()));
        var played = Assert.Single(Items(Section(history, "history")))!;
        Assert.Equal(scene.Arrival.Id.ToString(), played["item"]!["id"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Notifications_offer_read_and_delete_and_recommendation_notes_report_and_block(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var movie = await TmdbMovieAsync(scene, "Dune", "438631");
        var sender = await BrowseSeed.UserAsync(scene.Host, scene.MoviesId);
        var recommendation = await SocialSeed.RecommendAsync(scene.Host, sender, movie.Id, scene.User.Id, "Musst du sehen.");
        var name = await SocialSeed.NameAsync(scene.Host, sender);

        var full = (await scene.Kit.AssertRouteAsync("notifications", scene.User))[KitCatalogue.Full];

        var toolbar = Assert.Single(full["toolbar"]!.AsArray())!;
        Assert.Equal("markAllNotificationsRead", toolbar["action"]!["operation"]!.GetValue<string>());
        var notifications = Section(full, "notifications");
        Assert.Equal(("listNotifications", "/api/v1/notifications"), Source(notifications));
        Assert.Equal([("markNotificationRead", "POST", "view.actions.markRead.url"), ("deleteNotification", "DELETE", "view.actions.delete.url")],
            Calls(notifications["block"]));
        Assert.Equal("labels.text", notifications["block"]!["item"]!["children"]![0]!["props"]!["text"]!["$bind"]!.GetValue<string>());
        var notification = Assert.Single(Items(notifications))!;
        var id = notification["id"]!.GetValue<string>();
        Assert.Equal(($"{name} empfiehlt dir Dune.", $"/api/v1/notifications/{id}/read", $"/api/v1/notifications/{id}"),
            (notification["labels"]!["text"]!.GetValue<string>(), ActionUrl(notification, "markRead"), ActionUrl(notification, "delete")));
        var recommendations = Section(full, "recommendations");
        Assert.Equal(("listRecommendations", "/api/v1/recommendations"), Source(recommendations));
        Assert.Equal(
            [("dismissRecommendation", "POST", "view.actions.dismiss.url"), ("reportRecommendation", "POST", "view.actions.report.url"),
             ("blockUser", "PUT", "view.actions.blockSender.url")],
            Calls(recommendations["block"]));
        var entry = Assert.Single(Items(recommendations))!;
        Assert.Equal(("Musst du sehen.", $"{name} empfiehlt dir Dune."), (entry["note"]!.GetValue<string>(), entry["labels"]!["text"]!.GetValue<string>()));
        Assert.Equal(($"/api/v1/recommendations/{recommendation}/report", $"/api/v1/users/me/blocks/{sender}", $"/api/v1/recommendations/{recommendation}/dismiss"),
            (ActionUrl(entry, "report"), ActionUrl(entry, "blockSender"), ActionUrl(entry, "dismiss")));
        Assert.Contains("user-blocks", recommendations["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));

        using (var read = await scene.Host.SendAsync(HttpMethod.Post, $"/notifications/{id}/read", null, scene.User.Id))
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        var afterRead = Assert.Single(Items(Section((await scene.Kit.AssertRouteAsync("notifications", scene.User))[KitCatalogue.Full], "notifications")))!;
        Assert.Equal((null, $"/api/v1/notifications/{id}"), (ActionUrl(afterRead, "markRead"), ActionUrl(afterRead, "delete")));

        using var block = await scene.Host.SendAsync(HttpMethod.Put, $"/users/me/blocks/{sender}", null, scene.User.Id);
        Assert.Equal(HttpStatusCode.NoContent, block.StatusCode);
        var blocked = await scene.Kit.GetAsync("notifications", KitCatalogue.Full, scene.User);
        Assert.DoesNotContain(blocked["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == "recommendations");
        Assert.DoesNotContain("Musst du sehen.", blocked.ToJsonString(), StringComparison.Ordinal);
    }
}
