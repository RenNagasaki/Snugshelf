using System.Text.Json.Nodes;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Views.Sections;

/// <summary>
/// The web page of an engine action from a loaded addon (<see cref="WebPageCaseAddon"/>, contract 1.8.0): a hand-off to it
/// without the engine, the engine itself with it, and nothing for a mark copied out of a host-built section. Both providers.
/// </summary>
public sealed class AddonWebPageTests(PostgresFixture postgres)
{
    private const string HostTrailerPage = "https://www.youtube.com/watch?v=tFMo3UJ4B4g";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary><c>label: type target</c> of every button that has an action.</summary>
    private static IEnumerable<string> Buttons(JsonNode? blocks) =>
        blocks!.AsArray().Select(b => $"{b!["props"]!["label"]}: {b["action"]!["type"]} {b["action"]!["url"] ?? b["action"]!["engine"]}");

    private static JsonNode Block(JsonObject document, string section) =>
        Assert.Single(document["sections"]!.AsArray(), s => s!["id"]!.GetValue<string>() == section)!["block"]!;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_marked_engine_action_becomes_a_handoff_without_the_engine_and_a_copied_host_mark_does_not(DatabaseKind kind)
    {
        var (db, _) = await LoaderContributionTests.InstallCaseAsync(postgres, kind, typeof(WebPageCaseAddon), new JsonObject
        {
            ["libraryTypes"] = new JsonArray(SectionCaseAddon.Type),
            ["engines"] = new JsonArray("audio-player"),
        }, new Dictionary<string, string> { ["en"] = """{ "libraryTypes.tapes": "Tapes" }""" }, ">=1.8 <2");
        var catalogue = new HeldCatalogue();
        catalogue.Release();
        await using var host = await AddonFixtures.StartAsync(db, catalogue.Use);
        var state = await AddonFixtures.StateAsync(db, LoaderContributionTests.AddonId);
        Assert.True(state.Status == AddonStatus.Loaded, state.Reason);
        var library = await host.CreateLibraryAsync("Kassetten", SectionCaseAddon.Type, host.Folder("tapes"));
        var tape = await host.AddItemAsync(library.Id, ItemKind.Parse(SectionCaseAddon.Kind), "Mixtape", file: Path.Combine(host.Folder("tapes"), "mix.mp3"));
        await using (var context = await host.ContextAsync())
        {
            context.ExternalIds.Add(new ExternalId { ItemId = tape.Id, Provider = "tmdb", Value = "603" });
            await context.SaveChangesAsync(Ct);
        }
        var user = new KitUser(await BrowseSeed.UserAsync(host, library.Id), Admin: false);
        var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, user.Auth);

        var documents = await kit.AssertRouteAsync($"item/{tape.Id}", user);

        var without = documents[KitCatalogue.Primitive];
        Assert.Contains($"Trailer: handoff {HostTrailerPage}", Buttons(Block(without, "actions")["children"]));
        Assert.Equal(
            [
                $"Marked: handoff {WebPageCaseAddon.ListenPage}",
                $"Remarked: handoff {WebPageCaseAddon.OwnTrailerPage}",
                "Account: openUrl http://localhost/account",
            ],
            Buttons(Block(without, "own")["children"]));
        Assert.Equal([$"Toolbar: handoff {WebPageCaseAddon.ListenPage}"], Buttons(without["toolbar"]));
        Assert.Equal("""{"type":"handoff","url":{"$bind":"page"},"label":"Play"}""", Block(without, "tracks")["item"]!["action"]!.ToJsonString());

        var full = documents[KitCatalogue.Full];
        Assert.Equal(
            [
                "Marked: engine audio-player", "Unmarked: engine audio-player", "Copied: engine trailer-embed", "Remarked: engine trailer-embed",
                "Bound outside: engine audio-player", "Account: openUrl http://localhost/account",
            ],
            Buttons(Block(full, "own")["children"]));
        Assert.Equal("audio-player", Block(full, "tracks")["item"]!["action"]!["engine"]!.GetValue<string>());

        Assert.Equal(["Marked: engine audio-player", "Unmarked: engine audio-player", "Bound outside: engine audio-player", "Account: handoff http://localhost/account"],
            Buttons(Block(documents[KitCatalogue.Tv], "own")["children"]));
    }
}
