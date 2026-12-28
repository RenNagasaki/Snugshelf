using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Social;

namespace Snugshelf.IntegrationTests.Views.Sections;

/// <summary>
/// The item sections of contract 1.7.0 from a loaded addon (<see cref="SectionCaseAddon"/>): the sections in the addon's
/// order, the trailer hand-off kept on a returned section and lost on a copy, nothing for a changed request, a hidden item
/// or a hidden parent, and no failure while the catalogue provider is silent. Both providers.
/// </summary>
public sealed class AddonItemSectionsTests(PostgresFixture postgres)
{
    private const string TrailerPage = "https://www.youtube.com/watch?v=tFMo3UJ4B4g";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(ItemHost Host, ViewTestKit Kit, KitUser User, Item Tape, Item Similar, Item Hidden) : IAsyncDisposable
    {
        public string Route => $"item/{Tape.Id}";

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<Scene> StartAsync(DatabaseKind kind, HeldCatalogue catalogue)
    {
        var (db, _) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(SectionCaseAddon), new JsonObject
        {
            ["libraryTypes"] = new JsonArray(SectionCaseAddon.Type),
            ["engines"] = new JsonArray("audio-player"),
            ["slots"] = new JsonArray("item.end:" + SectionCaseAddon.SlotName),
        }, new Dictionary<string, string> { ["en"] = """{ "libraryTypes.tapes": "Tapes" }""" }, ">=1.7 <2");
        var host = await AddonFixtures.StartAsync(db, catalogue.Use);
        var state = await AddonFixtures.StateAsync(db, LoaderContributionTests.AddonId);
        Assert.True(state.Status == AddonStatus.Loaded, state.Reason);
        var kindOfTape = ItemKind.Parse(SectionCaseAddon.Kind);
        var tapes = await host.CreateLibraryAsync("Kassetten", SectionCaseAddon.Type, host.Folder("tapes"));
        var hidden = await host.CreateLibraryAsync("Privat", SectionCaseAddon.Type, host.Folder("private"));
        var tape = await host.AddItemAsync(tapes.Id, kindOfTape, "Mixtape", file: Path.Combine(host.Folder("tapes"), "mix.mp3"));
        var similar = await host.AddItemAsync(tapes.Id, kindOfTape, "Demo");
        var secret = await host.AddItemAsync(hidden.Id, kindOfTape, "Secret");
        await using (var context = await host.ContextAsync())
        {
            context.ExternalIds.AddRange(
                new ExternalId { ItemId = tape.Id, Provider = "tmdb", Value = "603" },
                new ExternalId { ItemId = similar.Id, Provider = "tmdb", Value = "686" },
                new ExternalId { ItemId = secret.Id, Provider = "tmdb", Value = "1" });
            await context.SaveChangesAsync(Ct);
        }
        var user = new KitUser(await BrowseSeed.UserAsync(host, tapes.Id), Admin: false);
        return new Scene(host, await ViewTestKit.CreateAsync(host.Host, host.Client, user.Auth), user, tape, similar, secret);
    }

    private static HeldCatalogue Answering()
    {
        var catalogue = new HeldCatalogue(1, 686);
        catalogue.Release();
        return catalogue;
    }

    /// <summary>The sections of the item view itself, without the slot section of the Library fixture.</summary>
    private static List<string> SectionIds(JsonObject document) =>
        [.. document["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()).Where(id => !id.Contains(':', StringComparison.Ordinal))];

    private static JsonNode Section(JsonObject document, string id) => Assert.Single(document["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == id)!;

    private static JsonNode? TrailerAction(JsonObject document, string section) =>
        Section(document, section)["block"]!["children"]!.AsArray().SingleOrDefault(b => b!["props"]!["label"]!.GetValue<string>() == "Trailer")?["action"];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_addon_view_gets_working_sections_with_its_ids_titles_and_order(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, Answering());
        var author = await BrowseSeed.UserAsync(scene.Host, scene.Tape.LibraryId);
        await SocialSeed.ReviewAsync(scene.Host, scene.Tape.Id, author, "Laut.");

        var full = (await scene.Kit.AssertRouteAsync(scene.Route, scene.User))[KitCatalogue.Full];

        Assert.Equal("Mixtape", full["title"]!.GetValue<string>());
        Assert.Equal(["header", "actions", "pictures", "reviews", "similar"], SectionIds(full));
        var header = Section(full, "header")["block"]!["props"]!;
        Assert.Equal(("Side A", "Track 1"), (header["subtitle"]!.GetValue<string>(), header["caption"]!.GetValue<string>()));
        Assert.Equal(("Covers", "Voices"), (Section(full, "pictures")["title"]!.GetValue<string>(), Section(full, "reviews")["title"]!.GetValue<string>()));
        Assert.Equal([scene.Similar.Id.ToString()], Section(full, "similar")["data"]!["items"]!.AsArray().Select(e => e!["id"]!.GetValue<string>()));
        var buttons = Section(full, "actions")["block"]!["children"]!.AsArray();
        Assert.Equal(["Abspielen", "Gesehen", "Trailer", "Lieblingsregal", "Merkregal", "Empfehlen", "Rezension schreiben"],
            buttons.Select(b => b!["props"]!["label"]!.GetValue<string>()));
        Assert.Equal(("audio-player", scene.Tape.Id.ToString()),
            (buttons[0]!["action"]!["engine"]!.GetValue<string>(), buttons[0]!["action"]!["params"]!["itemId"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_returned_section_keeps_the_trailer_handoff_and_a_copy_loses_it(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, Answering());
        Task<JsonObject> Get(string query, string? section = null) => scene.Kit.GetAsync(scene.Route + query, KitCatalogue.Primitive, scene.User, section: section);

        var returned = TrailerAction(await Get(string.Empty), "actions")!;
        Assert.Equal(("handoff", TrailerPage), (returned["type"]!.GetValue<string>(), returned["url"]!.GetValue<string>()));
        Assert.Contains(TrailerPage, (await Get(string.Empty, "actions")).ToJsonString(), StringComparison.Ordinal);

        var copy = await Get("?case=copy");
        Assert.Equal("Mine", Section(copy, "actions")["title"]!.GetValue<string>());
        Assert.Null(TrailerAction(copy, "actions"));
        Assert.DoesNotContain(TrailerPage, (await Get("?case=copy", "actions")).ToJsonString(), StringComparison.Ordinal);

        var slot = TrailerAction(await Get("?case=slot"), $"{LoaderContributionTests.AddonId}:{SectionCaseAddon.SlotName}")!;
        Assert.Equal(("handoff", TrailerPage), (slot["type"]!.GetValue<string>(), slot["url"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_changed_request_a_hidden_item_and_a_hidden_parent_answer_nothing(DatabaseKind kind)
    {
        await using var scene = await StartAsync(kind, Answering());

        foreach (var other in (Item[])[scene.Hidden, scene.Similar])
        {
            var foreign = await scene.Kit.GetAsync($"{scene.Route}?case=foreign&other={other.Id}", KitCatalogue.Full, scene.User);
            Assert.Equal("refused", foreign["title"]!.GetValue<string>());
        }
        using var hidden = await scene.Kit.SendAsync($"item/{scene.Hidden.Id}", KitCatalogue.Full, scene.User.Auth);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        var child = await scene.Host.AddItemAsync(scene.Tape.LibraryId, scene.Tape.Kind, "Side B", scene.Similar.Id);
        await scene.Host.AddItemAsync(scene.Hidden.LibraryId, scene.Tape.Kind, "Hidden side", scene.Hidden.Id);
        var visibleParent = await scene.Kit.GetAsync($"{scene.Route}?other={scene.Similar.Id}", KitCatalogue.Full, scene.User);
        Assert.Equal([child.Id.ToString()], Section(visibleParent, "children")["data"]!["items"]!.AsArray().Select(e => e!["id"]!.GetValue<string>()));
        var hiddenParent = await scene.Kit.GetAsync($"{scene.Route}?other={scene.Hidden.Id}", KitCatalogue.Full, scene.User);
        Assert.DoesNotContain("children", SectionIds(hiddenParent));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_silent_catalogue_provider_leaves_the_addon_view_at_200(DatabaseKind kind)
    {
        var catalogue = new HeldCatalogue(686);
        await using var scene = await StartAsync(kind, catalogue);

        var request = scene.Kit.GetAsync(scene.Route, KitCatalogue.Full, scene.User);
        await catalogue.HeldAsync(Ct);
        await catalogue.Clock.PageWaitsAsync(Ct);
        catalogue.Clock.Advance(HeldCatalogue.BudgetClock.Budget);

        Assert.Equal(["header", "actions"], SectionIds(await request));
        catalogue.Release();
        Assert.Equal(["header", "actions", "pictures", "similar"], SectionIds(await scene.Kit.GetAsync(scene.Route, KitCatalogue.Full, scene.User)));
        Assert.Equal((1, 1), catalogue.Calls);
    }
}
