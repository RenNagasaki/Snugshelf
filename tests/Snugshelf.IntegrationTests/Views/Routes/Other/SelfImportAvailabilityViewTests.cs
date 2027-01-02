using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Views.Engine;
using Snugshelf.Tests.Shared.FirstParty;
using static Snugshelf.IntegrationTests.Views.Routes.Other.OtherJson;

namespace Snugshelf.IntegrationTests.Views.Routes.Other;

/// <summary>
/// The tab <c>self-import</c> and its view while the type <c>plex</c> is available, disabled without a restart, off at the
/// start and enabled again, each with and without another addon that has a settings tab. Both providers.
/// </summary>
public sealed class SelfImportAvailabilityViewTests(PostgresFixture postgres)
{
    private const string SelfImport = "settings/self-import";
    private const string YouTubeTab = "addon/snugshelf.youtube/settings/youtube";

    private static readonly string[] BuiltInTabs =
    [
        .. new[] { "account", "sections", "playback", "languages", "notifications", "appearance", "home", "sidebar", "devices", "api-keys", "self-import", "blocked", "export" }
            .Select(key => "settings/" + key),
    ];

    private static readonly TestFirstPartyBundle WithoutYouTube = new(TestFirstPartyBundle.FoldersWithout(AddonFixtures.YouTubeId));

    public static TheoryData<DatabaseKind, bool> Cases()
    {
        var cases = new TheoryData<DatabaseKind, bool>();
        foreach (var kind in Enum.GetValues<DatabaseKind>())
        {
            cases.Add(kind, true);
            cases.Add(kind, false);
        }
        return cases;
    }

    private static async Task SetEnabledAsync(ViewScene scene, bool enabled)
    {
        using var response = await scene.Host.SendAsync(HttpMethod.Put, $"/addons/{AddonFixtures.PlexId}/enabled", new { enabled });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static void AssertSwitcher(JsonObject section, IReadOnlyList<string> routes, string? selected)
    {
        var props = section["block"]!["props"]!;
        Assert.Equal(routes, props["tabs"]!.AsArray().Select(t => Text(t!["route"])));
        Assert.Equal(selected, (string?)props["selected"]);
        Assert.Equal(selected is not null, props.AsObject().ContainsKey("selected"));
        AssertStaleOnAddons(section);
    }

    private static void AssertStaleOnAddons(JsonObject section) =>
        Assert.Equal(["addons-changed", "user-language"], section["staleOn"]!.AsArray().Select(Text).Order(StringComparer.Ordinal));

    private static async Task AssertViewsAsync(ViewScene scene, bool available, bool youTube)
    {
        string[] tabs = [.. BuiltInTabs.Where(t => available || t != SelfImport), .. youTube ? [YouTubeTab] : Array.Empty<string>()];

        var settings = await scene.Kit.AssertRouteAsync("settings", scene.User);
        AssertSwitcher(Section(settings[KitCatalogue.Full], "tabs"), tabs, null);
        Assert.Equal(tabs, Blocks(Section(settings[KitCatalogue.Primitive], "tabs")["block"]).Where(b => b["action"] is not null).Select(b => Text(b["action"]!["route"])));
        AssertSwitcher(Section(await scene.Kit.GetAsync("settings/account", KitCatalogue.Full, scene.User), "tabs"), tabs, "account");
        AssertSwitcher(await scene.Kit.GetAsync("settings/account", KitCatalogue.Full, scene.User, section: "tabs"), tabs, "account");
        if (youTube)
            AssertSwitcher(Section(await scene.Kit.GetAsync(YouTubeTab, KitCatalogue.Full, scene.User), "tabs"), tabs, "addon:snugshelf.youtube:youtube");

        var documents = await scene.Kit.AssertRouteAsync(SelfImport, scene.User);
        foreach (var (catalogue, document) in documents)
        {
            Assert.Equal(("Von Plex übernehmen", "tabs,plex"), (Text(document["title"]), string.Join(',', SectionIds(document))));
            AssertStaleOnAddons(Section(document, "plex"));
            var signIn = Blocks(Section(document, "plex")["block"]).Where(b => b["action"] is not null)
                .Select(b => (Text(b["props"]!["label"]), Text(b["action"]!["type"]), Text(b["action"]!["url"])));
            Assert.Equal(available ? [("Bei Plex anmelden", catalogue == KitCatalogue.Tv ? "handoff" : "openUrl", "http://localhost/account/plex")] : [], signIn);
        }
        AssertSwitcher(Section(documents[KitCatalogue.Full], "tabs"), tabs, available ? "self-import" : null);
        AssertSwitcher(await scene.Kit.GetAsync(SelfImport, KitCatalogue.Full, scene.User, section: "tabs"), tabs, available ? "self-import" : null);
        if (available)
            return;

        foreach (var (language, text) in new[]
        {
            ("de", "Der Import von Plex ist gerade nicht verfügbar. Versuch es später noch einmal oder frag einen Admin."),
            ("en", "The import from Plex is not available right now. Try again later or ask an admin."),
        })
        {
            var section = await scene.Kit.GetAsync(SelfImport, KitCatalogue.Full, scene.User, language, section: "plex");
            Assert.Equal([text], Blocks(section["block"]).Select(b => Text(b["props"]!["text"])));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task The_tab_and_the_sign_in_follow_the_addon(DatabaseKind kind, bool youTube)
    {
        void Configure(IServiceCollection services)
        {
            if (!youTube)
                services.UseFirstPartyBundle(WithoutYouTube);
        }

        await using var scene = await ViewScene.StartAsync(kind, postgres, Configure);
        await AssertViewsAsync(scene, available: true, youTube);

        await SetEnabledAsync(scene, false);
        await AssertViewsAsync(scene, available: false, youTube);
        await SetEnabledAsync(scene, true);
        await AssertViewsAsync(scene, available: true, youTube);

        await SetEnabledAsync(scene, false);
        await scene.RestartAsync(Configure);
        await AssertViewsAsync(scene, available: false, youTube);

        await SetEnabledAsync(scene, true);
        await scene.RestartAsync(Configure);
        await AssertViewsAsync(scene, available: true, youTube);
    }
}
