using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Resolution;
using static Snugshelf.Server.Tests.Views.Resolution.ResolverKit;

namespace Snugshelf.Server.Tests.Views.Resolution;

/// <summary>The resolver rules of VIEWS.md 6.4 besides the block fallbacks: versions, bindings, engines, web engine, icons, admin, store, empty sections.</summary>
public sealed class ViewResolverRuleTests
{
    private const string Caption = """{ "type": "text", "v": 1, "props": { "text": "Info" } }""";

    private static Block FirstChild(ViewDocument document) => document.Sections[0].Block.Children![0];

    private static string Sections(ViewDocument document) => Json(document)["sections"]!.ToJsonString();

    [Theory]
    [InlineData(new[] { 1, 2 }, "hubRow", 2)]
    [InlineData(new[] { 2, 3 }, "hubRow", 3)]
    [InlineData(new[] { 1 }, "hubRow", 1)]
    [InlineData(new[] { 4 }, "list", 1)]
    public void The_highest_version_both_sides_render_is_sent_else_the_fallback(int[] clientVersions, string expectedType, int expectedVersion)
    {
        var server = BlockCatalogueV1.Catalogue.WithVersions("hubRow", [1, 2, 3]);
        var client = ClientCatalogue([.. MandatoryPrimitives.Types, "hubRow"], versions: new Dictionary<string, int[]> { ["hubRow"] = clientVersions });
        var document = Document("""{ "id": "s", "block": { "type": "hubRow", "v": 1, "children": [ { "type": "text", "v": 1, "props": { "text": "a" } } ] } }""");

        var resolved = ViewResolver.Resolve(document, Context(client), new CloningTransform(), server);

        Assert.Equal(expectedType, resolved.Sections[0].Block.Type);
        Assert.Equal(expectedVersion, resolved.Sections[0].Block.V);
    }

    [Fact]
    public void A_binding_on_a_prop_not_declared_bindable_is_removed_and_unknown_literal_props_pass()
    {
        var document = Document("""
            { "id": "s", "block": { "type": "button", "v": 1,
              "props": { "label": { "$bind": "title" }, "style": { "$bind": "view.style" }, "glow": true, "shade": { "$bind": "view.shade" } },
              "action": { "type": "navigate", "route": "home" }, "a11y": { "label": "Start" } },
              "data": { "model": "ItemView", "item": { "id": "1" } } }
            """);

        var resolved = Resolve(document, Context(PrimitiveOnly()));

        AssertJson("""
            { "type": "button", "v": 1, "props": { "label": { "$bind": "title" }, "glow": true },
              "action": { "type": "navigate", "route": "home" }, "a11y": { "label": "Start" } }
            """, Json(resolved.Sections[0].Block));
    }

    [Theory]
    [InlineData("""{ "type": "navigate", "route": { "$bind": "view.route" } }""")]
    [InlineData("""{ "type": "present", "route": { "$bind": "view.route" } }""")]
    [InlineData("""{ "type": "call", "operation": "keepItem", "method": "POST", "url": { "$bind": "view.keepUrl" } }""")]
    [InlineData("""{ "type": "call", "operation": "setItemState", "method": "PUT", "url": "/api/v1/items/1/state", "body": { "watched": { "$bind": "userState.watched" } } }""")]
    [InlineData("""{ "type": "call", "operation": "keepItem", "method": "POST", "url": "/api/v1/items/1/keep", "then": { "type": "navigate", "route": { "$bind": "view.route" } } }""")]
    [InlineData("""{ "type": "engine", "engine": "video-player", "params": { "itemId": { "$bind": "id" } } }""")]
    public void An_action_with_a_binding_outside_an_item_template_is_removed_with_its_button(string action)
    {
        var button = $$"""{ "type": "button", "v": 1, "props": { "label": "Los" }, "action": {{action}}, "a11y": { "label": "Los" } }""";
        var outside = Document($$"""{ "id": "s", "block": { "type": "stack", "v": 1, "children": [ {{button}}, {{Caption}} ] } }""");
        var inside = Document($$"""{ "id": "s", "block": { "type": "list", "v": 1, "item": {{button}} }, "data": { "model": "ItemCard", "items": [ { "id": "1" } ] } }""");

        var resolvedOutside = Resolve(outside, Context(Full()));
        var resolvedInside = Resolve(inside, Context(Full()));

        AssertJson($$"""[ {{Caption}} ]""", Json(resolvedOutside.Sections[0].Block)["children"]);
        AssertJson(button, Json(resolvedInside.Sections[0].Block)["item"]);
    }

    public static TheoryData<string, bool> EveryEngine()
    {
        var data = new TheoryData<string, bool>();
        foreach (var engine in ViewEngines.All)
        {
            data.Add(engine.Type, true);
            data.Add(engine.Type, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryEngine))]
    public void A_missing_engine_becomes_a_handoff_with_a_web_url_else_its_button_goes(string engine, bool withWebUrl)
    {
        var document = Document($$"""
            { "id": "s", "block": { "type": "stack", "v": 1, "children": [
              { "type": "button", "v": 1, "props": { "label": "Los", "icon": "play" }, "action": { "type": "engine", "engine": "{{engine}}", "params": { "id": "1" } }, "a11y": { "label": "Los" } },
              {{Caption}} ] } }
            """);
        if (withWebUrl)
            FirstChild(document).WebUrl("https://www.youtube.com/watch?v=abc");

        var resolved = Resolve(document, Context(Full() with { Engines = [] }));

        var expected = withWebUrl
            ? $$"""
              [ { "type": "button", "v": 1, "props": { "label": "Los", "icon": "play" }, "action": { "type": "handoff", "url": "https://www.youtube.com/watch?v=abc", "label": "Los" }, "a11y": { "label": "Los" } },
                {{Caption}} ]
              """
            : $$"""[ {{Caption}} ]""";
        AssertJson(expected, Json(resolved.Sections[0].Block)["children"]);
    }

    [Fact]
    public void The_web_page_of_an_addon_counts_like_a_web_url_and_a_bound_one_only_inside_an_item_template()
    {
        const string button = """{ "type": "button", "v": 1, "props": { "label": "Los" }, "action": { "type": "engine", "engine": "audio-player", "params": {} }, "a11y": { "label": "Los" } }""";
        var literal = Document($$"""{ "id": "s", "block": {{button}} }""");
        literal.Sections[0].Block.Action!.AddonWebPage("https://example.org/listen");
        var outside = Document($$"""{ "id": "s", "block": {{button}} }""");
        outside.Sections[0].Block.Action!.AddonWebPage(PropValue.Bind("page"));
        var inside = Document($$"""{ "id": "s", "block": { "type": "list", "v": 1, "item": {{button}} }, "data": { "model": "Track", "items": [ { "page": "https://example.org/1" } ] } }""");
        inside.Sections[0].Block.Item!.Action!.AddonWebPage(PropValue.Bind("page"));

        var context = Context(PrimitiveOnly());

        AssertJson("""{ "type": "handoff", "url": "https://example.org/listen", "label": "Los" }""", Json(Resolve(literal, context).Sections[0].Block)["action"]);
        Assert.Empty(Resolve(outside, context).Sections);
        AssertJson("""{ "type": "handoff", "url": { "$bind": "page" }, "label": "Los" }""", Json(Resolve(inside, context).Sections[0].Block)["item"]!["action"]);
    }

    [Theory]
    [MemberData(nameof(EveryEngine))]
    public void A_section_left_without_content_by_a_missing_engine_is_dropped(string engine, bool withWebUrl)
    {
        var document = Document($$"""
            { "id": "actions", "block": { "type": "actionBar", "v": 1, "children": [
              { "type": "button", "v": 1, "props": { "label": "Los" }, "action": { "type": "engine", "engine": "{{engine}}", "params": { "id": "1" } }, "a11y": { "label": "Los" } } ] } },
            { "id": "caption", "block": {{Caption}} }
            """);
        if (withWebUrl)
            FirstChild(document).Action!.WebUrl("https://example.org/watch/1");

        var resolved = Resolve(document, Context(PrimitiveOnly()));

        Assert.Equal(withWebUrl ? ["actions", "caption"] : ["caption"], resolved.Sections.Select(s => s.Id));
        if (withWebUrl)
            Assert.Equal("https://example.org/watch/1", Assert.IsType<HandoffAction>(FirstChild(resolved).Action).Url.AsString());
    }

    [Fact]
    public void A_web_url_bound_to_the_entry_becomes_a_bound_handoff_inside_an_item_template_and_is_dropped_outside()
    {
        const string card = """
            { "type": "itemCard", "v": 1, "props": { "title": { "$bind": "title" } },
              "action": { "type": "engine", "engine": "youtube-embed", "params": { "videoId": { "$bind": "videoId" } } } }
            """;
        var template = Document($$"""
            { "id": "s", "block": { "type": "posterGrid", "v": 1, "item": {{card}} },
              "data": { "model": "YouTubeVideoView", "items": [ { "videoId": "abc", "title": "Pasta", "view": { "webUrl": "https://www.youtube.com/watch?v=abc" } } ] } }
            """);
        template.Sections[0].Block.Item!.Action!.WebUrl(PropValue.Bind("view.webUrl"));
        var outside = Document($$"""
            { "id": "s", "block": { "type": "stack", "v": 1, "children": [
              { "type": "button", "v": 1, "props": { "label": "Los" }, "action": { "type": "engine", "engine": "youtube-embed", "params": { "videoId": "abc" } }, "a11y": { "label": "Los" } },
              {{Caption}} ] } }
            """);
        FirstChild(outside).Action!.WebUrl(PropValue.Bind("view.webUrl"));
        var tv = ClientCatalogue(AllBlockTypes, ViewEngines.All.Select(e => e.Type), webEngine: false);

        var resolved = Resolve(template, Context(tv));
        var withEngine = Resolve(template, Context(Full()));
        var resolvedOutside = Resolve(outside, Context(tv));

        AssertJson("""
            { "type": "itemCard", "v": 1, "props": { "title": { "$bind": "title" } }, "action": { "type": "handoff", "url": { "$bind": "view.webUrl" }, "label": "" } }
            """, Json(resolved.Sections[0].Block)["item"]);
        AssertJson(card, Json(withEngine.Sections[0].Block)["item"]);
        AssertJson($$"""[ {{Caption}} ]""", Json(resolvedOutside.Sections[0].Block)["children"]);
    }

    [Fact]
    public void A_reported_engine_is_kept_and_a_card_without_its_engine_keeps_the_card()
    {
        var document = Document("""
            { "id": "s", "block": { "type": "list", "v": 1, "item": { "type": "stack", "v": 1, "children": [ { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } } ],
                "action": { "type": "engine", "engine": "video-player", "params": { "itemId": { "$bind": "id" }, "resume": true } } } },
              "data": { "model": "ItemCard", "items": [ { "id": "1", "title": "Arrival" } ] } }
            """);

        var with = Resolve(document, Context(ClientCatalogue(MandatoryPrimitives.Types, engines: ["video-player"])));
        var without = Resolve(document, Context(PrimitiveOnly()));

        Assert.Equal(Sections(document), Sections(with));
        AssertJson("""{ "type": "stack", "v": 1, "children": [ { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } } ] }""", Json(without.Sections[0].Block)["item"]);
    }

    [Theory]
    [InlineData("youtube-embed", true, "handoff")]
    [InlineData("youtube-embed", false, "engine")]
    [InlineData("trailer-embed", true, null)]
    [InlineData("trailer-embed", false, "engine")]
    [InlineData("video-player", true, "engine")]
    public void Web_players_need_the_web_engine_even_when_reported(string engine, bool noWebEngine, string? expectedAction)
    {
        var document = Document($$"""
            { "id": "s", "block": { "type": "stack", "v": 1, "children": [
              { "type": "button", "v": 1, "props": { "label": "Ansehen" }, "action": { "type": "engine", "engine": "{{engine}}", "params": { "videoKey": "abc" } }, "a11y": { "label": "Ansehen" } },
              {{Caption}} ] } }
            """);
        FirstChild(document).Action!.WebUrl("https://www.youtube.com/watch?v=abc");
        var catalogue = ClientCatalogue(MandatoryPrimitives.Types, engines: [engine], webEngine: !noWebEngine);

        var resolved = Resolve(document, Context(catalogue));

        var children = resolved.Sections[0].Block.Children!;
        if (expectedAction is null)
        {
            Assert.Equal(["text"], children.Select(c => c.Type));
            return;
        }

        var action = children[0].Action!;
        Assert.Equal(expectedAction, action is HandoffAction ? "handoff" : "engine");
        if (action is HandoffAction handoff)
        {
            Assert.Equal("https://www.youtube.com/watch?v=abc", handoff.Url.AsString());
            Assert.Equal("Ansehen", handoff.Label);
        }
    }

    [Fact]
    public void Without_a_web_engine_open_url_becomes_a_handoff_with_the_accessible_label()
    {
        var document = Document("""
            { "id": "s", "block": { "type": "button", "v": 1, "props": { "label": "Quelltext", "icon": "share" },
              "action": { "type": "openUrl", "url": "https://example.org/source" }, "a11y": { "label": "Quelltext von Snugshelf" } } }
            """);

        var tv = Resolve(document, Context(PrimitiveOnly(webEngine: false)));
        var web = Resolve(document, Context(PrimitiveOnly(webEngine: true)));

        AssertJson("""
            { "type": "button", "v": 1, "props": { "label": "Quelltext", "icon": "share" },
              "action": { "type": "handoff", "url": "https://example.org/source", "label": "Quelltext von Snugshelf" }, "a11y": { "label": "Quelltext von Snugshelf" } }
            """, Json(tv.Sections[0].Block));
        Assert.Equal(Sections(document), Sections(web));
    }

    [Fact]
    public void Without_a_web_engine_a_browser_flow_becomes_a_handoff_to_its_webui_page()
    {
        var document = Document("""
            { "id": "pin", "block": { "type": "button", "v": 1, "props": { "label": "Bei Plex anmelden" },
              "action": { "type": "call", "operation": "createSelfImportPin", "method": "POST", "url": "/api/v1/users/me/self-import/pin" }, "a11y": { "label": "Bei Plex anmelden" } } },
            { "id": "consent", "block": { "type": "stack", "v": 1, "a11y": { "label": "YouTube-Konto verknüpfen" },
              "children": [ { "type": "textField", "v": 1, "props": { "name": "account", "label": "Konto" } } ] } }
            """);
        document.Sections[0].Block.RequiresBrowser("/settings/self-import");
        document.Sections[1].Block.RequiresBrowser("/account/youtube");

        var tv = Resolve(document, Context(PrimitiveOnly(webEngine: false)));
        var web = Resolve(document, Context(PrimitiveOnly(webEngine: true)));

        AssertJson("""
            [ { "id": "pin", "block": { "type": "button", "v": 1, "props": { "label": "Bei Plex anmelden" },
                "action": { "type": "handoff", "url": "/settings/self-import", "label": "Bei Plex anmelden" }, "a11y": { "label": "Bei Plex anmelden" } } },
              { "id": "consent", "block": { "type": "handoff", "v": 1, "props": { "url": "/account/youtube", "label": "YouTube-Konto verknüpfen", "qr": true }, "a11y": { "label": "YouTube-Konto verknüpfen" } } } ]
            """, Json(tv)["sections"]);
        Assert.Equal(Sections(document), Sections(web));
    }

    [Fact]
    public void An_icon_the_client_did_not_report_becomes_its_label_and_an_icon_prop_is_dropped()
    {
        var document = Document("""
            { "id": "s", "block": { "type": "stack", "v": 1, "children": [
              { "type": "icon", "v": 1, "props": { "name": "search", "label": "Suche" } },
              { "type": "icon", "v": 1, "props": { "name": "play", "label": "Abspielen" } },
              { "type": "icon", "v": 1, "props": { "name": "rocket", "label": "Rakete" } },
              { "type": "icon", "v": 1, "props": { "name": "lock" } },
              { "type": "button", "v": 1, "props": { "label": "Suche", "icon": "search" }, "action": { "type": "navigate", "route": "search" }, "a11y": { "label": "Suche" } },
              { "type": "button", "v": 1, "props": { "label": "Los", "icon": "play" }, "action": { "type": "navigate", "route": "home" }, "a11y": { "label": "Los" } } ] } }
            """);

        var resolved = Resolve(document, Context(PrimitiveOnly(icons: ["play", "rocket"])));

        AssertJson("""
            [ { "type": "text", "v": 1, "props": { "text": "Suche" } },
              { "type": "icon", "v": 1, "props": { "name": "play", "label": "Abspielen" } },
              { "type": "text", "v": 1, "props": { "text": "Rakete" } },
              { "type": "button", "v": 1, "props": { "label": "Suche" }, "action": { "type": "navigate", "route": "search" }, "a11y": { "label": "Suche" } },
              { "type": "button", "v": 1, "props": { "label": "Los", "icon": "play" }, "action": { "type": "navigate", "route": "home" }, "a11y": { "label": "Los" } } ]
            """, Json(resolved.Sections[0].Block)["children"]);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Admin_content_needs_an_admin_in_a_client_with_the_admin_capability(bool userIsAdmin, bool clientAdmin, bool kept)
    {
        var document = Document("""
            { "id": "admin", "block": { "type": "text", "v": 1, "props": { "text": "Verwaltung" } } },
            { "id": "mixed", "block": { "type": "stack", "v": 1, "children": [
              { "type": "text", "v": 1, "props": { "text": "Jobs" } },
              { "type": "button", "v": 1, "props": { "label": "Alle" }, "action": { "type": "navigate", "route": "requests" }, "a11y": { "label": "Alle" } },
              { "type": "button", "v": 1, "props": { "label": "Mehr" }, "action": { "type": "navigate", "route": "about" }, "a11y": { "label": "Mehr" } } ],
              "action": { "type": "navigate", "route": "admin/jobs" } } }
            """);
        document.Sections[0].AdminOnly();
        var mixed = document.Sections[1].Block;
        mixed.Children![0].AdminOnly();
        mixed.Children[1].Action!.AdminOnly();
        mixed.Action!.AdminOnly();

        var resolved = Resolve(document, Context(ClientCatalogue(MandatoryPrimitives.Types, admin: clientAdmin), userIsAdmin));

        Assert.Equal(kept ? ["admin", "mixed"] : ["mixed"], resolved.Sections.Select(s => s.Id));
        var stack = resolved.Sections.Single(s => s.Id == "mixed").Block;
        Assert.Equal(kept ? ["Jobs", "Alle", "Mehr"] : ["Mehr"], stack.Children!.Select(c => c.Props!.Values.First().AsString()));
        Assert.Equal(kept, stack.Action is not null);
    }

    [Theory]
    [InlineData("apple", false)]
    [InlineData(null, true)]
    public void Store_hidden_nodes_are_removed_under_policy_apple(string? policy, bool kept)
    {
        var document = Document("""
            { "id": "progress", "block": { "type": "text", "v": 1, "props": { "text": "Wird geladen 40 %" } } },
            { "id": "card", "block": { "type": "stack", "v": 1, "children": [
              { "type": "text", "v": 1, "props": { "text": "Dune" } },
              { "type": "badge", "v": 1, "props": { "text": "4K" } } ] } }
            """);
        document.Sections[0].StoreHidden();
        document.Sections[1].Block.Children![1].StoreHidden();

        var resolved = Resolve(document, Context(ClientCatalogue(MandatoryPrimitives.Types, storePolicy: policy)));

        Assert.Equal(kept ? ["progress", "card"] : ["card"], resolved.Sections.Select(s => s.Id));
        Assert.Equal(kept ? ["text", "badge"] : ["text"], resolved.Sections[^1].Block.Children!.Select(c => c.Type));
    }

    [Theory]
    [InlineData("""{ "model": "ItemCard", "items": [] }""", false, false)]
    [InlineData("""{ "model": "ItemView" }""", false, false)]
    [InlineData("""{ "model": "ItemCard", "items": [] }""", true, true)]
    [InlineData("""{ "model": "ItemCard", "items": [ { "id": "1" } ] }""", false, true)]
    [InlineData("""{ "model": "ItemView", "item": { "id": "1" } }""", false, true)]
    public void A_data_section_without_entries_is_sent_only_with_an_empty_block(string data, bool withEmpty, bool kept)
    {
        var empty = withEmpty ? """, "empty": { "type": "emptyState", "v": 1, "props": { "title": "Nichts angefangen" } }""" : string.Empty;
        var document = Document($$"""
            { "id": "data", "block": { "type": "list", "v": 1, "item": { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } } }, "data": {{data}}{{empty}} },
            { "id": "static", "block": {{Caption}} }
            """);

        var resolved = Resolve(document, Context(PrimitiveOnly()));

        Assert.Equal(kept ? ["data", "static"] : ["static"], resolved.Sections.Select(s => s.Id));
        if (withEmpty)
        {
            AssertJson("""
                { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [ { "type": "text", "v": 1, "props": { "text": "Nichts angefangen", "style": "headline" } } ] }
                """, Json(resolved.Sections[0].Empty!));
        }
    }

    [Fact]
    public void A_block_type_outside_the_catalogue_is_sent_only_when_the_client_reported_that_version()
    {
        var document = Document($$"""
            { "id": "s", "block": { "type": "stack", "v": 1, "children": [ { "type": "addonCarousel", "v": 2, "props": { "speed": 3 } }, {{Caption}} ] } }
            """);

        var reported = Resolve(document, Context(ClientCatalogue([.. MandatoryPrimitives.Types, "addonCarousel"], versions: new Dictionary<string, int[]> { ["addonCarousel"] = [1, 2] })));
        var older = Resolve(document, Context(ClientCatalogue([.. MandatoryPrimitives.Types, "addonCarousel"])));

        Assert.Equal(["addonCarousel", "text"], reported.Sections[0].Block.Children!.Select(c => c.Type));
        Assert.Equal(2, reported.Sections[0].Block.Children![0].V);
        Assert.Equal(["text"], older.Sections[0].Block.Children!.Select(c => c.Type));
    }
}
