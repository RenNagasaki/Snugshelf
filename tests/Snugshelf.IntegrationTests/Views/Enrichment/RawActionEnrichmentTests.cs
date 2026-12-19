using Snugshelf.Core.Catalogue;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Social;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.IntegrationTests.YouTube;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Resolution;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;

namespace Snugshelf.IntegrationTests.Views.Enrichment;

/// <summary>
/// <c>view.actions</c> and the per-entry texts on raw answers with a catalogue and inside view documents (decision of
/// 2026-12-16): each name only when the caller may perform it, every URL a documented operation of its name, and the
/// URLs and bodies work when called. Without the header nothing changes. Both providers.
/// </summary>
public sealed class RawActionEnrichmentTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject? Actions(JsonNode? entry) => entry?["view"]?["actions"]?.AsObject();

    private static string[] Names(JsonNode? entry) => Actions(entry)?.Select(a => a.Key).Order(StringComparer.Ordinal).ToArray() ?? [];

    private static string Url(JsonNode? entry, string name) => Actions(entry)![name]!["url"]!.GetValue<string>();

    private static string? Label(JsonNode? entry, string name) => entry?["labels"]?[name]?.GetValue<string>();

    private static JsonObject Entry(JsonNode? list, Guid id, string idProperty = "id") =>
        Assert.Single(list!.AsArray(), e => e![idProperty]!.GetValue<string>() == id.ToString())!.AsObject();

    private static JsonArray Items(JsonObject document, string section) =>
        Assert.Single(document["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == section)!["data"]!["items"]!.AsArray();

    /// <summary>Every action of <paramref name="entry"/> calls the operation and method its name stands for on <paramref name="model"/>.</summary>
    private static void AssertDocumented(ViewTestKit kit, string model, JsonNode? entry)
    {
        foreach (var (name, action) in Actions(entry) ?? [])
        {
            var (operation, method) = ModelActions.ByModel[model][name];
            var url = action!["url"]!.GetValue<string>();
            Assert.True(kit.OperationMatches(operation, method, url), $"{model}.{name}: {method} {url} is not {operation}");
        }
    }

    private static Task<HttpResponseMessage> CallAsync(HttpClient client, HttpMethod method, JsonNode? entry, string name, AuthenticationHeaderValue auth) =>
        SendAsync(client, method, Url(entry, name), auth,
            content: Actions(entry)![name]!["body"] is { } body ? JsonContent.Create(body.DeepClone()) : null);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reviews_recommendations_and_notifications_offer_their_actions_and_texts_raw_and_in_documents(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var (client, kit, auth) = (scene.Host.Client, scene.Kit, scene.User.Auth);
        var dune = await SocialSeed.MovieAsync(scene.Host, scene.MoviesId, "Dune", "438631");
        var friend = await BrowseSeed.UserAsync(scene.Host, scene.MoviesId);
        var friendName = await SocialSeed.NameAsync(scene.Host, friend);
        var own = await SocialSeed.ReviewAsync(scene.Host, dune.Id, scene.User.Id, "Stark.");
        var foreign = await SocialSeed.ReviewAsync(scene.Host, dune.Id, friend, "Langatmig.");
        var recommendation = await SocialSeed.RecommendAsync(scene.Host, friend, dune.Id, scene.User.Id, "Schau mal");
        var full = kit.Hash(KitCatalogue.Full);

        var reviews = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/items/{dune.Id}/reviews", auth, full, "de"));
        var recommendations = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/recommendations", auth, full, "en"));
        var notifications = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/notifications", auth, full, "de"));

        Assert.Empty(Names(Entry(reviews["items"], own.Id)));
        var foreignReview = Entry(reviews["items"], foreign.Id);
        Assert.Equal(["blockAuthor", "report"], Names(foreignReview));
        Assert.Equal(($"/api/v1/reviews/{foreign.Id}/report", $"/api/v1/users/me/blocks/{friend}"), (Url(foreignReview, "report"), Url(foreignReview, "blockAuthor")));
        AssertDocumented(kit, EnrichedModels.ItemReviewView, foreignReview);

        var recommended = Entry(recommendations, recommendation);
        Assert.Equal(("Dune", $"{friendName} recommends Dune to you."), (Label(recommended, "title"), Label(recommended, "text")));
        Assert.Equal(["blockSender", "dismiss", "report"], Names(recommended));
        Assert.Equal($"/api/v1/users/me/blocks/{friend}", Url(recommended, "blockSender"));
        AssertDocumented(kit, EnrichedModels.RecommendationView, recommended);

        var notification = Assert.Single(notifications["items"]!.AsArray())!;
        Assert.Equal($"{friendName} empfiehlt dir Dune.", Label(notification, "text"));
        Assert.Equal(["delete", "markRead"], Names(notification));
        AssertDocumented(kit, EnrichedModels.NotificationView, notification);

        var item = await kit.GetAsync($"item/{dune.Id}", KitCatalogue.Full, scene.User);
        var bell = await kit.GetAsync("notifications", KitCatalogue.Full, scene.User, "en");
        Assert.Equal(["blockAuthor", "report"], Names(Entry(Items(item, "reviews"), foreign.Id)));
        Assert.Equal(["delete", "markRead"], Names(Assert.Single(Items(bell, "notifications"))));
        Assert.Equal($"{friendName} recommends Dune to you.", Label(Assert.Single(Items(bell, "notifications")), "text"));
        Assert.Equal(["blockSender", "dismiss", "report"], Names(Assert.Single(Items(bell, "recommendations"))));

        using (var read = await CallAsync(client, HttpMethod.Post, notification, "markRead", auth))
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        using (var report = await CallAsync(client, HttpMethod.Post, foreignReview, "report", auth))
            Assert.Equal(HttpStatusCode.NoContent, report.StatusCode);
        var afterRead = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/notifications", auth, full, "de"));
        Assert.Equal(["delete"], Names(Assert.Single(afterRead["items"]!.AsArray())));

        var plain = new[]
        {
            await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/items/{dune.Id}/reviews", auth)),
            await JsonAsync(await SendAsync(client, HttpMethod.Get, "/recommendations", auth)),
            await JsonAsync(await SendAsync(client, HttpMethod.Get, "/notifications", auth)),
        };
        Assert.DoesNotContain(plain, Enriched);
    }

    private static MediaRequest Request(Guid user, string tmdbId, MediaRequestStatus status) => new()
    {
        UserId = user, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = tmdbId, Title = "Title " + tmdbId, Year = 1999, Status = status, CreatedAt = ViewScene.Start,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Cancel_appears_on_own_open_requests_and_for_an_admin_only_in_an_admin_capable_client(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var client = scene.Host.Client;
        MediaRequest pending = Request(scene.User.Id, "603", MediaRequestStatus.Pending), failed = Request(scene.User.Id, "604", MediaRequestStatus.Failed),
            approved = Request(scene.User.Id, "605", MediaRequestStatus.Approved), others = Request(scene.Host.AdminId, "606", MediaRequestStatus.Sent);
        await using (var db = await scene.Host.ContextAsync())
        {
            db.MediaRequests.AddRange(pending, failed, approved, others);
            await db.SaveChangesAsync(Ct);
        }

        var mine = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/requests", scene.User.Auth, scene.Kit.Hash(KitCatalogue.Full)));
        var adminFull = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/requests?scope=all", scene.Admin.Auth, scene.Kit.Hash(KitCatalogue.Full)));
        var adminPlain = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/requests?scope=all", scene.Admin.Auth, scene.Kit.Hash(KitCatalogue.Primitive)));
        var document = await scene.Kit.GetAsync("requests", KitCatalogue.Full, scene.User);

        Assert.Equal(["cancel"], Names(Entry(mine["items"], pending.Id)));
        Assert.Equal(["cancel"], Names(Entry(mine["items"], failed.Id)));
        Assert.Empty(Names(Entry(mine["items"], approved.Id)));
        Assert.Equal($"/api/v1/requests/{pending.Id}", Url(Entry(mine["items"], pending.Id), "cancel"));
        AssertDocumented(scene.Kit, EnrichedModels.RequestView, Entry(mine["items"], pending.Id));
        Assert.All(new[] { pending, failed, approved, others }, r => Assert.Equal(["cancel"], Names(Entry(adminFull["items"], r.Id))));
        Assert.All(new[] { pending, failed, approved, others }, r => Assert.Empty(Names(Entry(adminPlain["items"], r.Id))));
        Assert.Equal(["cancel"], Names(Entry(Items(document, "mine"), pending.Id)));
        Assert.Empty(Names(Entry(Items(document, "mine"), approved.Id)));

        using (var cancel = await CallAsync(client, HttpMethod.Delete, Entry(mine["items"], pending.Id), "cancel", scene.User.Auth))
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
        var after = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/requests", scene.User.Auth, scene.Kit.Hash(KitCatalogue.Full)));
        Assert.DoesNotContain(after["items"]!.AsArray(), r => r!["id"]!.GetValue<string>() == pending.Id.ToString());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Playlist_entries_and_keep_marks_carry_working_remove_move_and_unkeep_actions(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var (client, auth, full) = (scene.Host.Client, scene.User.Auth, scene.Kit.Hash(KitCatalogue.Full));
        var dune = (await BrowseSeed.AddAsync(scene.Host, scene.MoviesId, new SeedItem("Dune")))[0];
        var created = await JsonAsync(await SendAsync(client, HttpMethod.Post, "/playlists", auth, full,
            content: JsonContent.Create(new { name = "Abend", itemIds = new[] { scene.Arrival.Id, dune.Id } })), HttpStatusCode.Created);
        var id = created["id"]!.GetValue<string>();
        var entryIds = created["entries"]!.AsArray().Select(e => e!["entryId"]!.GetValue<string>()).ToArray();

        var playlist = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/playlists/{id}", auth, full));
        var entries = playlist["entries"]!.AsArray();
        Assert.Equal(["moveDown", "remove"], Names(entries[0]));
        Assert.Equal(["moveUp", "remove"], Names(entries[1]));
        Assert.Equal(["moveDown", "remove"], Names(created["entries"]![0]));
        Assert.All(entries, e => AssertDocumented(scene.Kit, EnrichedModels.PlaylistEntryView, e));

        var reordered = await JsonAsync(await CallAsync(client, HttpMethod.Put, entries[0], "moveDown", auth));
        Assert.Equal(entryIds.Reverse(), reordered["entries"]!.AsArray().Select(e => e!["entryId"]!.GetValue<string>()));
        using (var removed = await CallAsync(client, HttpMethod.Delete, entries[1], "remove", auth))
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var left = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/playlists/{id}", auth, full));
        Assert.Equal(["remove"], Names(Assert.Single(left["entries"]!.AsArray())));

        var kept = await JsonAsync(await SendAsync(client, HttpMethod.Post, $"/items/{dune.Id}/keep", auth, full, content: JsonContent.Create(new { })));
        var keeps = await JsonAsync(await SendAsync(client, HttpMethod.Get, "/users/me/keeps", auth, full));
        Assert.Equal($"/api/v1/items/{dune.Id}/keep", Url(kept, "unkeep"));
        Assert.Equal($"/api/v1/items/{dune.Id}/keep", Url(Assert.Single(keeps.AsArray()), "unkeep"));
        AssertDocumented(scene.Kit, EnrichedModels.KeepMarkView, kept);
        using (var unkeep = await CallAsync(client, HttpMethod.Delete, kept, "unkeep", auth))
            Assert.Equal(HttpStatusCode.NoContent, unkeep.StatusCode);
        Assert.Empty((await JsonAsync(await SendAsync(client, HttpMethod.Get, "/users/me/keeps", auth, full))).AsArray());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Remove_from_collection_only_on_cards_of_a_manual_collection_the_caller_may_edit_and_the_etag_follows_it(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var (client, full) = (scene.Host.Client, scene.Kit.Hash(KitCatalogue.Full));
        var own = await JsonAsync(await SendAsync(client, HttpMethod.Post, "/collections", scene.User.Auth, content: JsonContent.Create(new
        {
            libraryId = scene.MoviesId, name = "Lieblinge", kind = "manual", itemIds = new[] { scene.Arrival.Id },
        })), HttpStatusCode.Created);
        var shared = await JsonAsync(await SendAsync(client, HttpMethod.Post, "/collections", scene.Admin.Auth, content: JsonContent.Create(new
        {
            libraryId = scene.MoviesId, name = "Klassiker", kind = "manual", shared = true, itemIds = new[] { scene.Arrival.Id },
        })), HttpStatusCode.Created);
        var (ownId, sharedId) = (own["id"]!.GetValue<string>(), shared["id"]!.GetValue<string>());

        var page = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/collections/{ownId}", scene.User.Auth, full));
        var listed = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/items?collectionId={ownId}", scene.User.Auth, full));
        var document = await scene.Kit.GetAsync($"collection/{ownId}", KitCatalogue.Full, scene.User);
        var sharedDocument = await scene.Kit.GetAsync($"collection/{sharedId}", KitCatalogue.Full, scene.User);

        var card = Assert.Single(page["items"]!.AsArray());
        Assert.Equal(["removeFromCollection"], Names(card));
        Assert.Equal($"/api/v1/collections/{ownId}/items", Url(card, "removeFromCollection"));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["remove"] = new JsonArray(scene.Arrival.Id.ToString()) }, Actions(card)!["removeFromCollection"]!["body"]));
        Assert.Empty(Names(page["collection"]!["preview"]![0]));
        Assert.Equal(["removeFromCollection"], Names(Assert.Single(listed["items"]!.AsArray())));
        Assert.Equal(["removeFromCollection"], Names(Assert.Single(Items(document, "grid"))));
        Assert.Empty(Names(Assert.Single(Items(sharedDocument, "grid"))));
        AssertDocumented(scene.Kit, EnrichedModels.ItemCard, card);

        using var userResponse = await SendAsync(client, HttpMethod.Get, $"/items?collectionId={sharedId}", scene.User.Auth, full);
        var userEtag = userResponse.Headers.ETag!;
        var asUser = await JsonAsync(userResponse);
        // The same user promoted to admin: same cards and image signatures, only the action is new.
        var promoted = new KitUser(scene.User.Id, Admin: true).Auth;
        using var adminResponse = await SendAsync(client, HttpMethod.Get, $"/items?collectionId={sharedId}", promoted, full, ifNoneMatch: userEtag);
        var adminEtag = adminResponse.Headers.ETag!;
        var asAdmin = await JsonAsync(adminResponse);
        Assert.Empty(Names(Assert.Single(asUser["items"]!.AsArray())));
        Assert.Equal(["removeFromCollection"], Names(Assert.Single(asAdmin["items"]!.AsArray())));
        Actions(asAdmin["items"]![0])!.Parent!.AsObject().Remove("actions");
        Assert.True(JsonNode.DeepEquals(asUser, asAdmin), "the answers differ only in the action");
        Assert.NotEqual(userEtag.Tag, adminEtag.Tag);

        var changed = await JsonAsync(await CallAsync(client, HttpMethod.Put, card, "removeFromCollection", scene.User.Auth));
        Assert.Equal(0, changed["itemCount"]!.GetValue<int>());
        Assert.Empty((await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/items?collectionId={ownId}", scene.User.Auth)))["items"]!.AsArray());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task YouTube_videos_offer_the_watched_toggle_raw_and_through_a_document_source(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(YouTubeHosts.ChannelA, "Kochkanal", ViewScene.Start.AddYears(-1))] };
        fake.Feed(YouTubeHosts.ChannelA, "Kochkanal", null, ("vidAAAAAAA1", "Pasta", ViewScene.Start.AddHours(-3)));
        await using var scene = await ViewScene.StartAsync(kind, postgres, s => YouTubeHosts.Configure(s, fake));
        var library = (await YouTubeHosts.CreateLibraryAsync(scene.Host)).Id;
        await YouTubeHosts.ConfigureClientAsync(scene.Host);
        await YouTubeHosts.SeedLinkAsync(scene.Host, scene.Host.AdminId, ViewScene.Start.AddDays(-1));
        var (client, auth, full) = (scene.Host.Client, scene.Admin.Auth, scene.Kit.Hash(KitCatalogue.Full));

        var feed = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/youtube/libraries/{library}/videos", auth, full, "de"));
        var plain = await JsonAsync(await SendAsync(client, HttpMethod.Get, $"/youtube/libraries/{library}/videos", auth));
        var video = Assert.Single(feed["items"]!.AsArray())!;
        var url = $"/api/v1/youtube/libraries/{library}/videos/vidAAAAAAA1/state";

        Assert.Equal(["unwatched", "watched"], Names(video));
        Assert.Equal((url, url), (Url(video, "watched"), Url(video, "unwatched")));
        Assert.Equal("Kochkanal · vor 3 Stunden", Label(video, "subtitle"));
        AssertDocumented(scene.Kit, EnrichedModels.YouTubeVideoView, video);
        Assert.False(Enriched(plain));

        var watched = await JsonAsync(await CallAsync(client, HttpMethod.Put, video, "watched", auth));
        Assert.True(watched["watched"]!.GetValue<bool>());
        var unwatched = await JsonAsync(await CallAsync(client, HttpMethod.Put, video, "unwatched", auth));
        Assert.False(unwatched["watched"]!.GetValue<bool>());

        var transform = scene.Host.Host.Services.GetRequiredService<IDocumentDataTransform>();
        var catalogue = await scene.Host.Host.Services.GetRequiredService<ClientCatalogueStore>().FindAsync(full, Ct);
        var data = transform.Apply(new SectionData
        {
            Model = "YouTubeFeedPage",
            Item = plain.DeepClone().AsObject(),
            Source = new DataSource { Operation = "listYouTubeVideos", Url = $"/api/v1/youtube/libraries/{library}/videos?limit=30" },
        }, new ResolveContext(catalogue!, full, UserIsAdmin: false, "en"));
        var inDocument = data.Item!["items"]![0]!;
        Assert.Equal((url, "Kochkanal · 3 hours ago"), (Url(inDocument, "watched"), Label(inDocument, "subtitle")));
    }
}
