using System.Text.Json.Nodes;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Resolution;
using static Snugshelf.Server.Tests.Views.Resolution.ResolverKit;

namespace Snugshelf.Server.Tests.Views.Resolution;

/// <summary>Every semantic block of VIEWS.md 6.6 for a client that lacks it, at every block position (VIEWS.md 6.4 rule 1, 11).</summary>
public sealed class SemanticFallbackTests
{
    private const string ImagePoster = """{ "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3", "placeholder": { "$bind": "title" } }, "a11y": { "decorative": true } }""";
    private const string ImageBackdrop = """{ "type": "image", "v": 1, "props": { "url": { "$bind": "view.backdrop" }, "aspect": "16:9", "placeholder": { "$bind": "title" } }, "a11y": { "decorative": true } }""";
    private const string CardTitle = """{ "type": "text", "v": 1, "props": { "text": { "$bind": "title" }, "style": "body", "maxLines": 2 } }""";
    private const string CardSubtitle = """{ "type": "text", "v": 1, "props": { "text": { "$bind": "labels.subtitle" }, "style": "secondary", "maxLines": 1 } }""";
    private const string CardProgress = """{ "type": "progress", "v": 1, "props": { "value": { "$bind": "view.progress" } } }""";
    private const string DefaultCard = $$"""{ "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [ {{ImagePoster}}, {{CardTitle}}, {{CardSubtitle}} ] }""";

    private const string NavButton = """{ "type": "button", "v": 1, "props": { "label": "Fuer dich", "icon": "play" }, "action": { "type": "navigate", "route": "home" }, "a11y": { "label": "Fuer dich" } }""";
    private const string WatchedButton = """{ "type": "button", "v": 1, "props": { "label": "Gesehen", "icon": "check" }, "action": { "type": "call", "operation": "setItemState", "method": "PUT", "url": "/api/v1/items/1/state", "body": { "watched": true } }, "a11y": { "label": "Gesehen" } }""";
    private const string ReportButton = """{ "type": "button", "v": 1, "props": { "label": "Melden" }, "action": { "type": "present", "route": { "$bind": "view.route" } }, "a11y": { "label": "Melden" } }""";
    private const string MoveButton = """{ "type": "button", "v": 1, "props": { "label": "Nach oben" }, "action": { "type": "call", "operation": "setOwnSidebarOrder", "method": "PUT", "url": "/api/v1/users/me/sidebar-order" }, "a11y": { "label": "Nach oben" } }""";
    private const string SortOptions = """[ { "value": "title", "label": "Titel" }, { "value": "addedAt", "label": "Hinzugefuegt" } ]""";
    private const string VersionOptions = """[ { "value": "a", "label": "4K" }, { "value": "b", "label": "1080p" } ]""";
    private const string LanguageOptions = """[ { "value": "original", "label": "Original" }, { "value": "none", "label": "Keine" } ]""";
    private const string ApproveSubmit = """{ "type": "submit", "operation": "approveDeviceCode", "method": "POST", "url": "/api/v1/auth/device/approve" }""";
    private const string RequestSubmit = """{ "type": "submit", "operation": "createRequest", "method": "POST", "url": "/api/v1/requests" }""";

    /// <summary>Per semantic block: a block as the covered views send it, and its tree for a primitive-only client.</summary>
    private static readonly Dictionary<string, (string Sample, string Expected)> Cases = new(StringComparer.Ordinal)
    {
        ["navigation"] = (
            $$"""{ "type": "navigation", "v": 1, "children": [ {{NavButton}} ] }""",
            $$"""{ "type": "list", "v": 1, "children": [ {{NavButton}} ] }"""),
        ["tabs"] = (
            """{ "type": "tabs", "v": 1, "props": { "selected": "shelf", "tabs": [ { "key": "start", "label": "Start", "route": "library/1/start" }, { "key": "shelf", "label": "Regal", "route": "library/1/shelf" } ] } }""",
            """
            { "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [
              { "type": "button", "v": 1, "props": { "label": "Start", "style": "secondary" }, "action": { "type": "navigate", "route": "library/1/start", "replace": true }, "a11y": { "label": "Start" } },
              { "type": "button", "v": 1, "props": { "label": "Regal", "style": "primary" }, "action": { "type": "navigate", "route": "library/1/shelf", "replace": true }, "a11y": { "label": "Regal" } } ] }
            """),
        ["hero"] = (
            """{ "type": "hero", "v": 1, "props": { "mode": "random" }, "item": { "type": "itemCard", "v": 1, "props": { "style": "backdrop" }, "action": { "type": "navigate", "route": { "$bind": "view.route" } } } }""",
            $$"""
            { "type": "list", "v": 1, "props": { "mode": "random" }, "item": { "type": "stack", "v": 1, "props": { "axis": "vertical" },
              "children": [ {{ImageBackdrop}}, {{CardTitle}}, {{CardSubtitle}} ], "action": { "type": "navigate", "route": { "$bind": "view.route" } } } }
            """),
        ["hubRow"] = (
            """{ "type": "hubRow", "v": 1, "props": { "style": "landscape" }, "item": { "type": "itemCard", "v": 1, "props": { "progress": { "$bind": "view.progress" } } } }""",
            $$"""
            { "type": "list", "v": 1, "props": { "style": "landscape" }, "item": { "type": "stack", "v": 1, "props": { "axis": "vertical" },
              "children": [ {{ImagePoster}}, {{CardTitle}}, {{CardSubtitle}}, {{CardProgress}} ] } }
            """),
        ["itemCard"] = (
            """
            { "type": "itemCard", "v": 1, "props": { "title": "Arrival", "progress": { "$bind": "view.progress" }, "watched": { "$bind": "userState.watched" }, "badge": { "$bind": "labels.deleteAt" } },
              "action": { "type": "navigate", "route": "item/1" }, "a11y": { "label": "Arrival" } }
            """,
            $$"""
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
                { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3", "placeholder": "Arrival" }, "a11y": { "decorative": true } },
                { "type": "text", "v": 1, "props": { "text": "Arrival", "style": "body", "maxLines": 2 } },
                {{CardSubtitle}}, {{CardProgress}},
                { "type": "badge", "v": 1, "props": { "text": { "$bind": "labels.deleteAt" } } } ],
              "action": { "type": "navigate", "route": "item/1" }, "a11y": { "label": "Arrival" } }
            """),
        ["posterGrid"] = (
            """{ "type": "posterGrid", "v": 1, "props": { "letterIndex": true }, "item": { "type": "itemCard", "v": 1 } }""",
            $$"""{ "type": "grid", "v": 1, "props": { "letterIndex": true }, "item": {{DefaultCard}} }"""),
        ["filterBar"] = (
            $$"""
            { "type": "filterBar", "v": 1, "props": { "sort": "title", "sortLabel": "Sortierung", "sortOptions": {{SortOptions}}, "facetsUrl": "/api/v1/items/facets?libraryId=1",
              "filters": [ { "name": "genre", "label": "Genre", "options": [ { "value": "drama", "label": "Drama" } ], "value": "drama" } ] } }
            """,
            $$"""
            { "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [
              { "type": "select", "v": 1, "props": { "name": "sort", "label": "Sortierung", "options": {{SortOptions}}, "value": "title" } },
              { "type": "select", "v": 1, "props": { "name": "genre", "label": "Genre", "options": [ { "value": "drama", "label": "Drama" } ], "value": "drama" } } ] }
            """),
        ["detailHeader"] = (
            """{ "type": "detailHeader", "v": 1, "props": { "title": { "$bind": "title" }, "meta": { "$bind": "labels.meta" }, "overview": { "$bind": "summary" }, "poster": { "$bind": "view.poster" } } }""",
            """
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
              { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3" }, "a11y": { "decorative": true } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "title" }, "style": "title" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.meta" }, "style": "secondary" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "summary" }, "style": "body" } } ] }
            """),
        ["actionBar"] = (
            $$"""{ "type": "actionBar", "v": 1, "children": [ {{WatchedButton}} ] }""",
            $$"""{ "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [ {{WatchedButton}} ] }"""),
        ["versionPicker"] = (
            $$"""{ "type": "versionPicker", "v": 1, "props": { "name": "mediaVersionId", "label": "Version", "options": {{VersionOptions}}, "value": "a" } }""",
            $$"""{ "type": "select", "v": 1, "props": { "name": "mediaVersionId", "label": "Version", "options": {{VersionOptions}}, "value": "a" } }"""),
        ["seasonPicker"] = (
            """{ "type": "seasonPicker", "v": 1, "props": { "selected": "s2", "tabs": [ { "key": "s1", "label": "Staffel 1", "route": "item/s1" }, { "key": "s2", "label": "Staffel 2", "route": "item/s2" } ] } }""",
            """
            { "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [
              { "type": "button", "v": 1, "props": { "label": "Staffel 1", "style": "secondary" }, "action": { "type": "navigate", "route": "item/s1", "replace": true }, "a11y": { "label": "Staffel 1" } },
              { "type": "button", "v": 1, "props": { "label": "Staffel 2", "style": "primary" }, "action": { "type": "navigate", "route": "item/s2", "replace": true }, "a11y": { "label": "Staffel 2" } } ] }
            """),
        ["episodeList"] = (
            """{ "type": "episodeList", "v": 1 }""",
            $$"""{ "type": "list", "v": 1, "item": { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [ {{ImageBackdrop}}, {{CardTitle}}, {{CardSubtitle}}, {{CardProgress}} ] } }"""),
        ["castRow"] = (
            """{ "type": "castRow", "v": 1 }""",
            """
            { "type": "list", "v": 1, "item": { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
                { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3", "placeholder": { "$bind": "name" } }, "a11y": { "decorative": true } },
                { "type": "text", "v": 1, "props": { "text": { "$bind": "name" }, "style": "body", "maxLines": 2 } },
                { "type": "text", "v": 1, "props": { "text": { "$bind": "role" }, "style": "secondary", "maxLines": 1 } } ],
              "action": { "type": "navigate", "route": { "$bind": "view.route" } } } }
            """),
        ["reviewList"] = (
            $$"""{ "type": "reviewList", "v": 1, "item": {{ReportButton}} }""",
            $$"""
            { "type": "list", "v": 1, "item": { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
                { "type": "text", "v": 1, "props": { "text": { "$bind": "author.name" }, "style": "headline" } },
                { "type": "text", "v": 1, "props": { "text": { "$bind": "text" }, "style": "body" } },
                {{ReportButton}} ] } }
            """),
        ["ratingControl"] = (
            """{ "type": "ratingControl", "v": 1, "props": { "name": "rating", "label": "Bewertung", "options": [ { "value": "100", "label": "5" } ] } }""",
            """{ "type": "select", "v": 1, "props": { "name": "rating", "label": "Bewertung", "options": [ { "value": "100", "label": "5" } ] } }"""),
        ["searchField"] = (
            """{ "type": "searchField", "v": 1, "props": { "name": "q", "label": "Suche", "maxLength": 200 } }""",
            """{ "type": "textField", "v": 1, "props": { "name": "q", "label": "Suche", "maxLength": 200 } }"""),
        ["personHeader"] = (
            """{ "type": "personHeader", "v": 1, "props": { "name": { "$bind": "name" }, "photo": { "$bind": "view.poster" }, "knownFor": { "$bind": "labels.meta" }, "biography": { "$bind": "biography" } } }""",
            """
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
              { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3" }, "a11y": { "decorative": true } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "name" }, "style": "title" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.meta" }, "style": "secondary" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "biography" }, "style": "body" } } ] }
            """),
        ["requestCard"] = (
            """{ "type": "requestCard", "v": 1, "props": { "title": { "$bind": "title" }, "status": { "$bind": "labels.status" }, "quality": { "$bind": "labels.quality" } } }""",
            $$"""
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [ {{ImagePoster}}, {{CardTitle}},
              { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.status" }, "style": "secondary", "maxLines": 1 } },
              { "type": "badge", "v": 1, "props": { "text": { "$bind": "labels.quality" } } } ] }
            """),
        ["requestForm"] = (
            $$"""{ "type": "requestForm", "v": 1, "props": { "values": { "is4K": false } }, "children": [ { "type": "toggle", "v": 1, "props": { "name": "is4K", "label": "4K" } } ], "action": {{RequestSubmit}} }""",
            $$"""{ "type": "form", "v": 1, "props": { "values": { "is4K": false } }, "children": [ { "type": "toggle", "v": 1, "props": { "name": "is4K", "label": "4K" } } ], "action": {{RequestSubmit}} }"""),
        ["notificationItem"] = (
            """{ "type": "notificationItem", "v": 1, "props": { "icon": "bell", "iconLabel": "Benachrichtigung", "text": { "$bind": "title" }, "time": { "$bind": "labels.createdAt" } } }""",
            """
            { "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [
              { "type": "icon", "v": 1, "props": { "name": "bell", "label": "Benachrichtigung" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "title" }, "style": "body" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.createdAt" }, "style": "caption" } } ] }
            """),
        ["guideGrid"] = (
            """{ "type": "guideGrid", "v": 1 }""",
            """
            { "type": "list", "v": 1, "item": { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
                { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "1:1" }, "a11y": { "decorative": true } },
                { "type": "text", "v": 1, "props": { "text": { "$bind": "name" }, "style": "headline" } } ] } }
            """),
        ["channelTile"] = (
            """{ "type": "channelTile", "v": 1, "props": { "name": { "$bind": "name" }, "logo": { "$bind": "view.poster" }, "program": { "$bind": "labels.subtitle" }, "progress": { "$bind": "view.progress" } } }""",
            $$"""
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
              { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "1:1" }, "a11y": { "decorative": true } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "name" }, "style": "headline" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.subtitle" }, "style": "secondary" } },
              {{CardProgress}} ] }
            """),
        ["playlistRow"] = (
            """{ "type": "playlistRow", "v": 1, "children": [ { "type": "text", "v": 1, "props": { "text": { "$bind": "item.title" } } } ] }""",
            """{ "type": "list", "v": 1, "children": [ { "type": "text", "v": 1, "props": { "text": { "$bind": "item.title" } } } ] }"""),
        ["historyRow"] = (
            """{ "type": "historyRow", "v": 1, "props": { "time": { "$bind": "labels.playedAt" } } }""",
            """
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
              { "type": "text", "v": 1, "props": { "text": { "$bind": "item.title" }, "style": "body" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.playedAt" }, "style": "caption" } } ] }
            """),
        ["languagePicker"] = (
            $$"""{ "type": "languagePicker", "v": 1, "props": { "name": "audioLanguage", "label": "Audiosprache", "options": {{LanguageOptions}} } }""",
            $$"""{ "type": "select", "v": 1, "props": { "name": "audioLanguage", "label": "Audiosprache", "options": {{LanguageOptions}} } }"""),
        ["sortableList"] = (
            $$"""{ "type": "sortableList", "v": 1, "children": [ {{MoveButton}} ] }""",
            $$"""{ "type": "list", "v": 1, "children": [ {{MoveButton}} ] }"""),
        ["settingsGroup"] = (
            """{ "type": "settingsGroup", "v": 1, "props": { "title": "Wiedergabe", "help": "Gilt fuer alle Geraete" }, "children": [ { "type": "toggle", "v": 1, "props": { "name": "autoplay", "label": "Automatisch weiter" } } ] }""",
            """
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
              { "type": "text", "v": 1, "props": { "text": "Wiedergabe", "style": "headline" } },
              { "type": "text", "v": 1, "props": { "text": "Gilt fuer alle Geraete", "style": "secondary" } },
              { "type": "toggle", "v": 1, "props": { "name": "autoplay", "label": "Automatisch weiter" } } ] }
            """),
        ["emptyState"] = (
            """{ "type": "emptyState", "v": 1, "props": { "icon": "info", "title": "Nichts angefangen", "text": "Starte einen Film", "actionLabel": "Entdecken" }, "action": { "type": "navigate", "route": "discover" } }""",
            """
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
              { "type": "icon", "v": 1, "props": { "name": "info", "label": "Nichts angefangen" } },
              { "type": "text", "v": 1, "props": { "text": "Nichts angefangen", "style": "headline" } },
              { "type": "text", "v": 1, "props": { "text": "Starte einen Film", "style": "secondary" } },
              { "type": "button", "v": 1, "props": { "label": "Entdecken", "style": "primary" }, "action": { "type": "navigate", "route": "discover" }, "a11y": { "label": "Entdecken" } } ] }
            """),
        ["qrSignIn"] = (
            $$"""{ "type": "qrSignIn", "v": 1, "props": { "values": { "code": "" } }, "children": [ { "type": "textField", "v": 1, "props": { "name": "code", "label": "Code" } } ], "action": {{ApproveSubmit}} }""",
            $$"""{ "type": "form", "v": 1, "props": { "values": { "code": "" } }, "children": [ { "type": "textField", "v": 1, "props": { "name": "code", "label": "Code" } } ], "action": {{ApproveSubmit}} }"""),
    };

    public enum Position
    {
        SectionBlock,
        ItemTemplate,
        Children,
        Empty,
        Toolbar,
        FormFields,
    }

    public static TheoryData<string, Position> EveryBlockAtEveryPosition()
    {
        var data = new TheoryData<string, Position>();
        foreach (var type in SemanticTypes)
        {
            foreach (var position in Enum.GetValues<Position>())
                data.Add(type, position);
        }

        return data;
    }

    public static TheoryData<string> EverySemanticBlock() => [.. SemanticTypes];

    [Fact]
    public void The_catalogue_has_every_block_of_6_6_and_the_primitives_of_the_registration()
    {
        Assert.Equal(Cases.Keys.Order(StringComparer.Ordinal), SemanticTypes);
        var primitives = BlockCatalogueV1.Catalogue.Definitions.Where(d => d.IsPrimitive).Select(d => d.Type);
        Assert.Equal(MandatoryPrimitives.Types.Order(StringComparer.Ordinal), primitives.Order(StringComparer.Ordinal));
        Assert.All(BlockCatalogueV1.Catalogue.Definitions, d => Assert.Equal([1], d.Versions));
    }

    [Theory]
    [MemberData(nameof(EveryBlockAtEveryPosition))]
    public void A_semantic_block_the_client_lacks_resolves_to_its_primitive_tree(string type, Position position)
    {
        var (sample, expected) = Cases[type];

        var resolved = Json(Resolve(Place(sample, position), Context(PrimitiveOnly())));

        AssertJson(expected, At(resolved, position));
        Assert.All(Pairs(resolved), pair =>
        {
            Assert.Contains(pair.Type, MandatoryPrimitives.Types);
            Assert.Equal(MandatoryPrimitives.Version, pair.V);
        });
    }

    [Theory]
    [MemberData(nameof(EverySemanticBlock))]
    public void A_semantic_block_falls_back_one_step_when_the_client_has_the_fallback(string type)
    {
        var catalogue = ClientCatalogue(AllBlockTypes.Where(t => t != type));

        var resolved = Json(Resolve(Place(Cases[type].Sample, Position.SectionBlock), Context(catalogue)));

        var root = At(resolved, Position.SectionBlock)!;
        Assert.Equal(BlockCatalogueV1.Catalogue.Find(type)!.FallbackType, root["type"]!.GetValue<string>());
        Assert.All(Pairs(resolved), pair => Assert.True(catalogue.HasBlock(pair.Type, pair.V), $"{pair.Type} v{pair.V} was not reported"));
    }

    [Theory]
    [MemberData(nameof(EverySemanticBlock))]
    public void A_client_that_has_the_block_gets_it_unchanged(string type)
    {
        var document = Place(Cases[type].Sample, Position.SectionBlock);

        var resolved = Json(Resolve(document, Context(Full())));

        AssertJson(Cases[type].Sample, At(resolved, Position.SectionBlock));
    }

    private static Snugshelf.Addons.Abstractions.Views.ViewDocument Place(string block, Position position) =>
        position switch
        {
            Position.SectionBlock => Document($$"""{ "id": "s", "block": {{block}} }"""),
            Position.ItemTemplate => Document($$"""{ "id": "s", "block": { "type": "list", "v": 1, "item": {{block}} }, "data": { "model": "ItemCard", "items": [ { "id": "e1" } ] } }"""),
            Position.Children => Document($$"""{ "id": "s", "block": { "type": "stack", "v": 1, "children": [ {{block}} ] } }"""),
            Position.Empty => Document($$"""
                { "id": "s", "block": { "type": "list", "v": 1, "item": { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } } },
                  "data": { "model": "ItemCard", "items": [] }, "empty": {{block}} }
                """),
            Position.Toolbar => Document(string.Empty, block),
            Position.FormFields => Document($$"""
                { "id": "s", "block": { "type": "form", "v": 1, "props": { "values": {} }, "children": [ {{block}} ],
                  "action": { "type": "submit", "operation": "updateOwnUser", "method": "PUT", "url": "/api/v1/users/me" } } }
                """),
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };

    private static JsonNode? At(JsonObject document, Position position) =>
        position switch
        {
            Position.SectionBlock => document["sections"]![0]!["block"],
            Position.ItemTemplate => document["sections"]![0]!["block"]!["item"],
            Position.Children or Position.FormFields => document["sections"]![0]!["block"]!["children"]![0],
            Position.Empty => document["sections"]![0]!["empty"],
            Position.Toolbar => document["toolbar"]![0],
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
}
