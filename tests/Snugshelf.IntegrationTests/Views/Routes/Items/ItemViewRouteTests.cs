using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Social;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;

namespace Snugshelf.IntegrationTests.Views.Routes.Items;

/// <summary>
/// <c>item/{id}</c> of movies, shows, seasons, episodes and clips (VIEWS.md 8.2, 8.4, plan T10): the movie detail as in
/// the 8.4 example, the trailer per catalogue, report and block bound to <c>view.actions</c> of foreign reviews only, blocked authors left out, the
/// show opened at the last played season, the play target's progress and caption on show and season headers, 404 after
/// losing access, all through the kit. Both providers.
/// </summary>
public sealed class ItemViewRouteTests(PostgresFixture postgres)
{
    private const string TrailerKey = "tFMo3UJ4B4g";

    private const string MovieJson = """
        {"adult": false, "id": 603, "title": "Arrival", "original_language": "en", "vote_average": 7.9, "vote_count": 18000,
         "images": {"backdrops": [{"file_path": "/b1.jpg", "iso_639_1": null, "width": 3840, "height": 2160}], "posters": []},
         "videos": {"results": [
           {"iso_639_1": "en", "name": "Official Trailer", "key": "tFMo3UJ4B4g", "site": "YouTube", "type": "Trailer", "official": true, "published_at": "2016-01-01T00:00:00.000Z"}]}}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject Section(JsonObject document, string id) =>
        Assert.Single(document["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == id)!.AsObject();

    private static IReadOnlyList<string> SectionIds(JsonObject document) =>
        [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>())];

    private static JsonArray Buttons(JsonObject document) => Section(document, "actions")["block"]!["children"]!.AsArray();

    private static JsonObject Button(JsonObject document, string label) =>
        Assert.Single(Buttons(document), b => b!["props"]!["label"]!.GetValue<string>() == label)!.AsObject();

    private static JsonArray Items(JsonObject section) => section["data"]!["items"]!.AsArray();

    private static string? ActionUrl(JsonNode entry, string name) => entry["view"]?["actions"]?[name]?["url"]?.GetValue<string>();

    private static async Task TmdbAsync(ItemHost host, Guid itemId)
    {
        await using var db = await host.ContextAsync();
        db.ExternalIds.Add(new ExternalId { ItemId = itemId, Provider = "tmdb", Value = "603" });
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<Guid> CreditAsync(ItemHost host, Guid itemId, string name, string role)
    {
        await using var db = await host.ContextAsync();
        var person = new Person { Name = name, NameKey = name.ToUpperInvariant() };
        db.People.Add(person);
        db.Credits.Add(new Credit { ItemId = itemId, PersonId = person.Id, Kind = CreditKind.Actor, Role = role, Order = 0 });
        await db.SaveChangesAsync(Ct);
        return person.Id;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Snugshelf.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Snugshelf.slnx not found above the test output.");
    }

    /// <summary><paramref name="node"/> without the accessible names the engine adds (the 8.4 examples leave them out).</summary>
    private static JsonNode? WithoutA11y(JsonNode? node)
    {
        var copy = node?.DeepClone();
        Strip(copy);
        return copy;

        static void Strip(JsonNode? value)
        {
            if (value is JsonObject obj)
            {
                obj.Remove("a11y");
                foreach (var (_, child) in obj)
                    Strip(child);
            }
            else if (value is JsonArray array)
            {
                foreach (var child in array)
                    Strip(child);
            }
        }
    }

    /// <summary>The 8.4 movie example with its ids replaced by the scene's.</summary>
    private static JsonObject MovieExample(Guid movieId, Guid personId)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "tests", "Snugshelf.IntegrationTests", "Views", "Engine", "views-8.4-examples.json"))
            .Replace("0193a1", movieId.ToString(), StringComparison.Ordinal)
            .Replace("0193p1", personId.ToString(), StringComparison.Ordinal);
        return Assert.Single(JsonNode.Parse(text)!.AsArray(), e => e!["route"]!.GetValue<string>() == $"item/{movieId}")!.AsObject();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_movie_detail_has_the_structure_of_the_8_4_example(DatabaseKind kind)
    {
        var web = new FakeWeb().JsonFor("/3/movie/603", "append_to_response=images", MovieJson);
        await using var scene = await ViewScene.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        await TmdbAsync(scene.Host, scene.Arrival.Id);
        var personId = await CreditAsync(scene.Host, scene.Arrival.Id, "Amy Adams", "Louise Banks");
        var route = $"item/{scene.Arrival.Id}";

        var documents = await scene.Kit.AssertRouteAsync(route, scene.User);

        var full = documents[KitCatalogue.Full];
        var example = MovieExample(scene.Arrival.Id, personId);
        Assert.Equal(["header", "actions", "cast", "gallery"], SectionIds(full));
        Assert.Equal("Arrival", full["title"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(Section(example, "header")["block"], WithoutA11y(Section(full, "header")["block"])));
        Assert.Equal("getItem", Section(full, "header")["data"]!["source"]!["operation"]!.GetValue<string>());
        var exampleButtons = Section(example, "actions")["block"]!["children"]!.AsArray();
        Assert.Equal(["Abspielen", "Gesehen", "Trailer", "Lieblingsregal", "Merkregal", "Empfehlen", "Rezension schreiben"],
            Buttons(full).Select(b => b!["props"]!["label"]!.GetValue<string>()));
        for (var i = 0; i < exampleButtons.Count; i++)
            Assert.True(JsonNode.DeepEquals(exampleButtons[i], WithoutA11y(Buttons(full)[i])), $"button {i}: {Buttons(full)[i]!.ToJsonString()}");
        Assert.Equal("initial", Section(full, "actions")["focus"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(Section(example, "cast")["block"], WithoutA11y(Section(full, "cast")["block"])));
        Assert.Equal("Besetzung", Section(full, "cast")["title"]!.GetValue<string>());
        var credit = Assert.Single(Items(Section(full, "cast")))!;
        Assert.Equal(("Amy Adams", "Louise Banks", $"person/{personId}"),
            (credit["name"]!.GetValue<string>(), credit["role"]!.GetValue<string>(), credit["view"]!["route"]!.GetValue<string>()));
        Assert.Equal($"/api/v1/items/{scene.Arrival.Id}/extras", Section(full, "gallery")["data"]!["source"]!["url"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_trailer_is_a_handoff_for_a_web_client_without_the_embed_and_absent_without_a_web_engine(DatabaseKind kind)
    {
        var web = new FakeWeb().JsonFor("/3/movie/603", "append_to_response=images", MovieJson);
        await using var scene = await ViewScene.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        await TmdbAsync(scene.Host, scene.Arrival.Id);
        var route = $"item/{scene.Arrival.Id}";

        var documents = await scene.Kit.AssertRouteAsync(route, scene.User);

        var handoff = Button(documents[KitCatalogue.Primitive], "Trailer")["action"]!;
        Assert.Equal(("handoff", $"https://www.youtube.com/watch?v={TrailerKey}"), (handoff["type"]!.GetValue<string>(), handoff["url"]!.GetValue<string>()));
        Assert.DoesNotContain(Buttons(documents[KitCatalogue.Tv]), b => b!["props"]!["label"]!.GetValue<string>() == "Trailer");
        Assert.Equal("trailer-embed", Button(documents[KitCatalogue.Full], "Trailer")["action"]!["engine"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Foreign_reviews_carry_report_and_block_and_the_own_review_does_not(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var other = await BrowseSeed.UserAsync(scene.Host, scene.MoviesId);
        var foreign = await SocialSeed.ReviewAsync(scene.Host, scene.Arrival.Id, other, "Grossartig.");
        var own = await SocialSeed.ReviewAsync(scene.Host, scene.Arrival.Id, scene.User.Id, "Meine Meinung.");
        var route = $"item/{scene.Arrival.Id}";

        var full = (await scene.Kit.AssertRouteAsync(route, scene.User))[KitCatalogue.Full];

        var reviews = Section(full, "reviews");
        Assert.Equal(("listItemReviews", $"/api/v1/items/{scene.Arrival.Id}/reviews"),
            (reviews["data"]!["source"]!["operation"]!.GetValue<string>(), reviews["data"]!["source"]!["url"]!.GetValue<string>()));
        var entries = Items(reviews).ToDictionary(e => e!["id"]!.GetValue<string>(), e => e!);
        Assert.Equal(new[] { foreign.Id, own.Id }.Select(id => id.ToString()).Order(StringComparer.Ordinal), entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(($"/api/v1/reviews/{foreign.Id}/report", $"/api/v1/users/me/blocks/{other}"),
            (ActionUrl(entries[foreign.Id.ToString()], "report"), ActionUrl(entries[foreign.Id.ToString()], "blockAuthor")));
        Assert.Null(entries[own.Id.ToString()]["view"]?["actions"]);
        var calls = reviews["block"]!["item"]!["children"]!.AsArray().Select(b => b!["action"]!).ToList();
        Assert.Equal(
            [("reportItemReview", "POST", "view.actions.report.url"), ("blockUser", "PUT", "view.actions.blockAuthor.url")],
            calls.Select(a => (a["operation"]!.GetValue<string>(), a["method"]!.GetValue<string>(), a["url"]!["$bind"]!.GetValue<string>())));
        Assert.Equal(
            [
                """{"message":"Diese Rezension den Admins melden?","confirmLabel":"Ja, melden"}""",
                """{"message":"Diese Person blockieren? Du siehst dann keine Rezensionen und Empfehlungen mehr von ihr.","confirmLabel":"Ja, blockieren","destructive":true}""",
            ],
            calls.Select(a => a["confirm"]!.ToJsonString()));
        Assert.All(calls, a => Assert.Equal("reviews", a["then"]!["sections"]![0]!.GetValue<string>()));
        Assert.Contains("user-blocks", reviews["staleOn"]!.AsArray().Select(s => s!.GetValue<string>()));
        var delete = Section(full, "own-review")["block"]!["action"]!;
        Assert.Equal(("deleteOwnItemReview", $"/api/v1/items/{scene.Arrival.Id}/reviews/me"), (delete["operation"]!.GetValue<string>(), delete["url"]!.GetValue<string>()));
        Assert.Equal("Deine Rezension bearbeiten", Button(full, "Deine Rezension bearbeiten")["props"]!["label"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_review_of_a_blocked_user_is_absent(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var blocked = await BrowseSeed.UserAsync(scene.Host, scene.MoviesId);
        var kept = await BrowseSeed.UserAsync(scene.Host, scene.MoviesId);
        await SocialSeed.ReviewAsync(scene.Host, scene.Arrival.Id, blocked, "Blockiert.");
        var visible = await SocialSeed.ReviewAsync(scene.Host, scene.Arrival.Id, kept, "Sichtbar.");
        using var block = await scene.Host.SendAsync(HttpMethod.Put, $"/users/me/blocks/{blocked}", null, scene.User.Id);
        Assert.Equal(HttpStatusCode.NoContent, block.StatusCode);

        var full = (await scene.Kit.AssertRouteAsync($"item/{scene.Arrival.Id}", scene.User))[KitCatalogue.Full];

        Assert.Equal([visible.Id.ToString()], Items(Section(full, "reviews")).Select(e => e!["id"]!.GetValue<string>()));
        Assert.DoesNotContain("Blockiert.", full.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_show_opens_the_season_of_the_last_played_episode(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var shows = await scene.Host.CreateLibraryAsync("Serien", ItemHost.Shows, scene.Host.Folder("shows"));
        var user = new KitUser(await BrowseSeed.UserAsync(scene.Host, shows.Id), Admin: false);
        var show = (await BrowseSeed.AddAsync(scene.Host, shows.Id, new SeedItem("Dark", VideoKinds.Show)))[0];
        var seasons = await BrowseSeed.AddAsync(scene.Host, shows.Id,
            new SeedItem("Staffel 1", VideoKinds.Season, ParentId: show.Id, Index: 1),
            new SeedItem("Staffel 2", VideoKinds.Season, ParentId: show.Id, Index: 2),
            new SeedItem("Staffel 3", VideoKinds.Season, ParentId: show.Id, Index: 3));
        var episodes = new List<Item>();
        foreach (var season in seasons)
        {
            episodes.AddRange(await BrowseSeed.AddAsync(scene.Host, shows.Id,
                new SeedItem($"{season.Title} A", VideoKinds.Episode, ParentId: season.Id, Index: 1, Versions: [(1920, 1080)]),
                new SeedItem($"{season.Title} B", VideoKinds.Episode, ParentId: season.Id, Index: 2, Versions: [(1920, 1080)])));
        }
        var route = $"item/{show.Id}";

        var unplayed = (await scene.Kit.AssertRouteAsync(route, user))[KitCatalogue.Full];
        Assert.Equal(seasons[0].Id.ToString(), Section(unplayed, "seasons")["block"]!["props"]!["selected"]!.GetValue<string>());

        await using (var db = await scene.Host.ContextAsync())
        {
            db.UserItemStates.Add(new UserItemState { UserId = user.Id, ItemId = episodes[3].Id, LastPlayedAt = ViewScene.Start.AddDays(-1), PlayCount = 1 });
            db.UserItemStates.Add(new UserItemState { UserId = user.Id, ItemId = episodes[4].Id, LastPlayedAt = ViewScene.Start.AddDays(-3), PlayCount = 1 });
            db.UserItemStates.Add(new UserItemState { UserId = scene.User.Id, ItemId = episodes[0].Id, LastPlayedAt = ViewScene.Start, PlayCount = 1 });
            await db.SaveChangesAsync(Ct);
        }

        var full = (await scene.Kit.AssertRouteAsync(route, user))[KitCatalogue.Full];

        Assert.Equal(["header", "actions", "seasons", "episodes"], SectionIds(full));
        var picker = Section(full, "seasons")["block"]!;
        Assert.Equal("seasonPicker", picker["type"]!.GetValue<string>());
        Assert.Equal(seasons[1].Id.ToString(), picker["props"]!["selected"]!.GetValue<string>());
        Assert.Equal(seasons.Select(s => $"item/{s.Id}"), picker["props"]!["tabs"]!.AsArray().Select(t => t!["route"]!.GetValue<string>()));
        var list = Section(full, "episodes");
        Assert.Equal("Staffel 2", list["title"]!.GetValue<string>());
        Assert.Equal($"/api/v1/items/{seasons[1].Id}/children", list["data"]!["source"]!["url"]!.GetValue<string>());
        Assert.Equal([episodes[2].Id.ToString(), episodes[3].Id.ToString()], Items(list).Select(e => e!["id"]!.GetValue<string>()));

        await scene.Kit.AssertRouteAsync($"item/{seasons[1].Id}", user);
        var episode = (await scene.Kit.AssertRouteAsync($"item/{episodes[3].Id}", user))[KitCatalogue.Full];
        Assert.Equal(["header", "actions"], SectionIds(episode));
        Assert.Equal("initial", Section(episode, "actions")["focus"]!.GetValue<string>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Show_and_season_headers_carry_the_progress_and_caption_of_the_play_target(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var folder = scene.Host.Folder("shows");
        var shows = await scene.Host.CreateLibraryAsync("Serien", ItemHost.Shows, folder);
        var user = new KitUser(await BrowseSeed.UserAsync(scene.Host, shows.Id), Admin: false);
        var show = await scene.Host.AddItemAsync(shows.Id, VideoKinds.Show, "Dark");
        var s1 = await scene.Host.AddItemAsync(shows.Id, VideoKinds.Season, "Staffel 1", show.Id, index: 1);
        var s2 = await scene.Host.AddItemAsync(shows.Id, VideoKinds.Season, "Staffel 2", show.Id, index: 2);
        var s1e1 = await scene.Host.AddItemAsync(shows.Id, VideoKinds.Episode, "S1E1", s1.Id, Path.Combine(folder, "s1e1.mkv"), 1);
        var s2e1 = await scene.Host.AddItemAsync(shows.Id, VideoKinds.Episode, "S2E1", s2.Id, Path.Combine(folder, "s2e1.mkv"), 1);
        var s2e2 = await scene.Host.AddItemAsync(shows.Id, VideoKinds.Episode, "S2E2", s2.Id, Path.Combine(folder, "s2e2.mkv"), 2);
        var s2e3 = await scene.Host.AddItemAsync(shows.Id, VideoKinds.Episode, "S2E3", s2.Id, Path.Combine(folder, "s2e3.mkv"), 3);

        var fresh = Section((await scene.Kit.AssertRouteAsync($"item/{show.Id}", user))[KitCatalogue.Full], "header")["block"]!["props"]!.AsObject();
        Assert.Null(fresh["progress"]);
        Assert.Equal("Staffel 1 \u2013 Folge 1", fresh["caption"]!.GetValue<string>());

        await using (var db = await scene.Host.ContextAsync())
        {
            db.Items.Single(i => i.Id == s2e3.Id).Runtime = TimeSpan.FromSeconds(1200);
            db.UserItemStates.AddRange(
                new UserItemState { UserId = user.Id, ItemId = s1e1.Id, Watched = true },
                new UserItemState { UserId = user.Id, ItemId = s2e1.Id, Watched = true },
                new UserItemState { UserId = user.Id, ItemId = s2e2.Id, Watched = true },
                new UserItemState { UserId = user.Id, ItemId = s2e3.Id, LastPlayedAt = ViewScene.Start, PlayCount = 1, PositionTicks = TimeSpan.FromSeconds(600).Ticks });
            await db.SaveChangesAsync(Ct);
        }

        var documents = await scene.Kit.AssertRouteAsync($"item/{show.Id}", user);

        var full = documents[KitCatalogue.Full];
        var header = Section(full, "header")["block"]!["props"]!;
        Assert.Equal((0.5, "Staffel 2 \u2013 Folge 3"), (header["progress"]!.GetValue<double>(), header["caption"]!.GetValue<string>()));
        using var api = await scene.Host.SendAsync(HttpMethod.Get, $"/items/{show.Id}/play-target", userId: user.Id);
        var target = await scene.Host.ReadAsync<PlayTargetView>(api);
        Assert.Equal(s2.Id, target.OpenSeasonId);
        Assert.Equal(target.OpenSeasonId.ToString(), Section(full, "seasons")["block"]!["props"]!["selected"]!.GetValue<string>());
        Assert.Equal(["Fortsetzen", "Von vorn"], Buttons(full).Take(2).Select(b => b!["props"]!["label"]!.GetValue<string>()));
        Assert.Equal((s2e3.Id.ToString(), true), (Buttons(full)[0]!["action"]!["params"]!["itemId"]!.GetValue<string>(),
            Buttons(full)[0]!["action"]!["params"]!["resume"]!.GetValue<bool>()));
        var primitive = Section(documents[KitCatalogue.Primitive], "header")["block"]!["children"]!.AsArray();
        var (bar, caption) = (primitive[^2]!, primitive[^1]!);
        Assert.Equal(("progress", 0.5), (bar["type"]!.GetValue<string>(), bar["props"]!["value"]!.GetValue<double>()));
        Assert.Equal(("text", "Staffel 2 \u2013 Folge 3", "caption"),
            (caption["type"]!.GetValue<string>(), caption["props"]!["text"]!.GetValue<string>(), caption["props"]!["style"]!.GetValue<string>()));
        var english = Section(await scene.Kit.GetAsync($"item/{show.Id}", KitCatalogue.Full, user, "en"), "header")["block"]!["props"]!;
        Assert.Equal("Season 2 \u2013 Episode 3", english["caption"]!.GetValue<string>());

        var season = Section((await scene.Kit.AssertRouteAsync($"item/{s2.Id}", user))[KitCatalogue.Full], "header")["block"]!["props"]!;
        Assert.Equal((0.5, "Folge 3"), (season["progress"]!.GetValue<double>(), season["caption"]!.GetValue<string>()));
        var episode = Section((await scene.Kit.AssertRouteAsync($"item/{s2e3.Id}", user))[KitCatalogue.Full], "header")["block"]!["props"]!;
        Assert.Equal(0.5, episode["progress"]!.GetValue<double>());
        Assert.Null(episode["caption"]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_clip_and_a_movie_with_two_versions_offer_a_version_picker(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var movie = (await BrowseSeed.AddAsync(scene.Host, scene.MoviesId, new SeedItem("Dune", Versions: [(1920, 1080), (3840, 2160)])))[0];
        var clip = (await BrowseSeed.AddAsync(scene.Host, scene.MoviesId, new SeedItem("Clip", VideoKinds.Clip, Versions: [(1280, 720)])))[0];

        var full = (await scene.Kit.AssertRouteAsync($"item/{movie.Id}", scene.User))[KitCatalogue.Full];
        var clipDocument = (await scene.Kit.AssertRouteAsync($"item/{clip.Id}", scene.User))[KitCatalogue.Full];

        var picker = Section(full, "versions")["block"]!;
        Assert.Equal("versionPicker", picker["type"]!.GetValue<string>());
        Assert.Equal(["2160p", "1080p"], picker["props"]!["options"]!.AsArray().Select(o => o!["label"]!.GetValue<string>()));
        Assert.Equal(["header", "actions"], SectionIds(clipDocument));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_item_of_a_library_the_user_lost_access_to_is_404(DatabaseKind kind)
    {
        await using var scene = await ViewScene.StartAsync(kind, postgres);
        var route = $"item/{scene.Arrival.Id}";
        await scene.Kit.GetAsync(route, KitCatalogue.Full, scene.User);

        using var revoke = await scene.Host.SendAsync(HttpMethod.Put, $"/users/{scene.User.Id}/libraries", new { libraryIds = Array.Empty<Guid>() });
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        BrowseSeed.InvalidateVisibility(scene.Host);

        using var lost = await scene.Kit.SendAsync(route, KitCatalogue.Full, scene.User.Auth);
        Assert.Equal(HttpStatusCode.NotFound, lost.StatusCode);
        using var sheet = await scene.Kit.SendAsync($"{route}/review", KitCatalogue.Full, scene.User.Auth);
        Assert.Equal(HttpStatusCode.NotFound, sheet.StatusCode);
        using var hidden = await scene.Kit.SendAsync($"item/{scene.Secret.Id}", KitCatalogue.Full, scene.Admin.Auth);
        Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);
    }
}
