using System.Text;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Tests.Views;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Resolution;
using static Snugshelf.Server.Tests.Views.Resolution.ResolverKit;

namespace Snugshelf.Server.Tests.Views.Resolution;

/// <summary>Whole documents: limits of VIEWS.md 4.1, the data transform, purity, annotations and the examples of 8.4.</summary>
public sealed class ViewResolverDocumentTests
{
    private const string Audiobook = """
        {
          "format": 1, "route": "item/0194b7", "title": "Der Report der Magd", "lang": "de", "kind": "page", "redirect": null,
          "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
          "sections": [
            { "id": "header", "block": { "type": "detailHeader", "v": 1, "props": { "title": { "$bind": "title" }, "meta": { "$bind": "labels.meta" }, "poster": { "$bind": "view.poster" } } },
              "data": { "model": "ItemView", "item": { "id": "0194b7", "title": "Der Report der Magd", "view": { "poster": "/api/v1/images/0194c0?st=..." },
                        "labels": { "meta": "Margaret Atwood - gelesen von Eva Mattes - 11 Std. 2 Min." } },
                        "source": { "operation": "getItem", "url": "/api/v1/items/0194b7", "next": null, "etag": "\"b1\"" } } },
            { "id": "actions", "block": { "type": "actionBar", "v": 1, "children": [
                { "type": "button", "v": 1, "props": { "label": "Weiterhoeren", "icon": "resume", "style": "primary" },
                  "action": { "type": "engine", "engine": "audio-player", "params": { "itemId": "0194b7", "resume": true } } } ] } },
            { "id": "chapters", "title": "Kapitel", "block": { "type": "list", "v": 1,
                "item": { "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [
                  { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } },
                  { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.duration" }, "style": "secondary" } } ] } },
              "data": { "model": "ItemCard", "items": [ { "id": "0194b8", "title": "Kapitel 1", "labels": { "duration": "24 Min." } } ],
                        "source": { "operation": "getItemChildren", "url": "/api/v1/items/0194b7/children", "next": null, "etag": "\"b2\"" } } }
          ]
        }
        """;

    /// <summary>The VIEWS.md 8.4 result for a client without <c>detailHeader</c> and <c>audio-player</c>; the poster is marked decorative (4.7).</summary>
    private const string AudiobookWithoutDetailHeader = """
        {
          "format": 1, "route": "item/0194b7", "title": "Der Report der Magd", "lang": "de", "kind": "page", "redirect": null,
          "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
          "sections": [
            { "id": "header", "block": { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
                { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3" }, "a11y": { "decorative": true } },
                { "type": "text", "v": 1, "props": { "text": { "$bind": "title" }, "style": "title" } },
                { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.meta" }, "style": "secondary" } } ] },
              "data": { "model": "ItemView", "item": { "id": "0194b7", "title": "Der Report der Magd", "view": { "poster": "/api/v1/images/0194c0?st=..." },
                        "labels": { "meta": "Margaret Atwood - gelesen von Eva Mattes - 11 Std. 2 Min." } },
                        "source": { "operation": "getItem", "url": "/api/v1/items/0194b7", "next": null, "etag": "\"b1\"" } } },
            { "id": "chapters", "title": "Kapitel", "block": { "type": "list", "v": 1,
                "item": { "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [
                  { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } },
                  { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.duration" }, "style": "secondary" } } ] } },
              "data": { "model": "ItemCard", "items": [ { "id": "0194b8", "title": "Kapitel 1", "labels": { "duration": "24 Min." } } ],
                        "source": { "operation": "getItemChildren", "url": "/api/v1/items/0194b7/children", "next": null, "etag": "\"b2\"" } } }
          ]
        }
        """;

    public static TheoryData<string> Examples() => [ViewExamples.Home, ViewExamples.LibraryShelf, ViewExamples.MovieDetail, ViewExamples.Requests];

    private static string ListSection(string id, int entries, int padding = 0, string? next = "/api/v1/items?cursor=abc")
    {
        var items = string.Join(", ", Enumerable.Range(0, entries).Select(i => $$"""{ "id": "{{id}}-{{i}}", "title": "{{new string('x', padding)}}" }"""));
        var nextJson = next is null ? "null" : $"\"{next}\"";
        return $$"""
            { "id": "{{id}}", "block": { "type": "list", "v": 1, "item": { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } } },
              "data": { "model": "ItemCard", "items": [ {{items}} ], "source": { "operation": "listItems", "url": "/api/v1/items?libraryId=1", "next": {{nextJson}}, "etag": null } } }
            """;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void A_primitive_only_client_gets_the_examples_of_8_4_in_primitives_only(string example)
    {
        var document = Parse(example);
        var resolved = Json(Resolve(document, Context(PrimitiveOnly(webEngine: false))));

        Assert.Equal(document.Sections.Select(s => s.Id), resolved["sections"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
        Assert.All(Pairs(resolved), pair => Assert.Contains(pair.Type, MandatoryPrimitives.Types));
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void A_client_with_the_whole_catalogue_gets_the_examples_unchanged(string example)
    {
        var document = Parse(example);

        var resolved = Resolve(document, Context(Full(), userIsAdmin: true));

        AssertJson(ViewJson.Serialize(document), Json(resolved));
    }

    [Fact]
    public void The_audiobook_example_resolves_to_the_fallback_example_of_8_4()
    {
        var catalogue = ClientCatalogue(AllBlockTypes.Where(t => t != "detailHeader"), ViewEngines.All.Select(e => e.Type).Where(e => e != ViewEngines.AudioPlayer));

        var resolved = Resolve(Parse(Audiobook), Context(catalogue));

        AssertJson(AudiobookWithoutDetailHeader, Json(resolved));
    }

    [Fact]
    public void The_movie_detail_without_engines_keeps_the_watched_toggle_and_drops_play_and_trailer()
    {
        var resolved = Resolve(Parse(ViewExamples.MovieDetail), Context(PrimitiveOnly()));

        var actions = resolved.Sections.Single(s => s.Id == "actions").Block;
        Assert.Equal("stack", actions.Type);
        var watched = Assert.Single(actions.Children!);
        Assert.IsType<ToggleAction>(watched.Action);
    }

    [Theory]
    [InlineData(40, 40)]
    [InlineData(41, 40)]
    [InlineData(45, 40)]
    public void A_document_carries_at_most_40_sections(int sections, int expected)
    {
        var document = Document(string.Join(", ", Enumerable.Range(0, sections).Select(i => $$"""{ "id": "s{{i}}", "block": { "type": "text", "v": 1, "props": { "text": "{{i}}" } } }""")));

        var resolved = Resolve(document, Context(PrimitiveOnly()));

        Assert.Equal(Enumerable.Range(0, expected).Select(i => $"s{i}"), resolved.Sections.Select(s => s.Id));
    }

    [Fact]
    public void Dropped_sections_do_not_count_against_the_40()
    {
        var hidden = string.Join(", ", Enumerable.Range(0, 5).Select(i => $$"""{ "id": "h{{i}}", "block": { "type": "stack", "v": 1, "children": [ { "type": "button", "v": 1, "props": { "label": "x" }, "action": { "type": "engine", "engine": "video-player" } } ] } }"""));
        var shown = string.Join(", ", Enumerable.Range(0, 40).Select(i => $$"""{ "id": "s{{i}}", "block": { "type": "text", "v": 1, "props": { "text": "{{i}}" } } }"""));

        var resolved = Resolve(Document(hidden + ", " + shown), Context(PrimitiveOnly()));

        Assert.Equal(Enumerable.Range(0, 40).Select(i => $"s{i}"), resolved.Sections.Select(s => s.Id));
    }

    [Theory]
    [InlineData(60, 60, "/api/v1/items?cursor=abc")]
    [InlineData(61, 60, null)]
    [InlineData(100, 60, null)]
    public void Inline_entries_beyond_60_are_cut_and_the_client_pages_from_the_first_page(int entries, int expected, string? expectedNext)
    {
        var resolved = Resolve(Document(ListSection("grid", entries)), Context(PrimitiveOnly()));

        var data = resolved.Sections[0].Data!;
        Assert.Equal(Enumerable.Range(0, expected).Select(i => $"grid-{i}"), data.Items!.Select(e => e!["id"]!.GetValue<string>()));
        Assert.Equal(expectedNext, data.Source!.Next);
        Assert.Equal("/api/v1/items?libraryId=1", data.Source.Url);
    }

    [Fact]
    public void A_document_over_512_KiB_loses_inline_entries_from_the_last_section_backwards_but_no_section()
    {
        var document = Document(string.Join(", ", ListSection("a", 60, 4500), ListSection("b", 60, 4500), ListSection("c", 60, 500)));
        Assert.InRange(Encoding.UTF8.GetByteCount(ViewJson.Serialize(document)), 560_000, 600_000);

        var resolved = Resolve(document, Context(PrimitiveOnly()));

        var bytes = Encoding.UTF8.GetByteCount(ViewJson.Serialize(resolved));
        Assert.InRange(bytes, ViewResolver.MaxDocumentBytes - 5000, ViewResolver.MaxDocumentBytes);
        Assert.Equal(["a", "b", "c"], resolved.Sections.Select(s => s.Id));
        Assert.Equal(60, resolved.Sections[0].Data!.Items!.Count);
        Assert.Equal("/api/v1/items?cursor=abc", resolved.Sections[0].Data!.Source!.Next);
        Assert.Empty(resolved.Sections[2].Data!.Items!);
        Assert.Null(resolved.Sections[2].Data!.Source!.Next);
        Assert.InRange(resolved.Sections[1].Data!.Items!.Count, 1, 59);
        Assert.Null(resolved.Sections[1].Data!.Source!.Next);
    }

    [Fact]
    public void A_document_within_512_KiB_keeps_every_entry()
    {
        var document = Document(string.Join(", ", ListSection("a", 60, 2500), ListSection("b", 60, 2500), ListSection("c", 60, 2500)));
        Assert.InRange(Encoding.UTF8.GetByteCount(ViewJson.Serialize(document)), 400_000, ViewResolver.MaxDocumentBytes);

        var resolved = Resolve(document, Context(PrimitiveOnly()));

        Assert.All(resolved.Sections, s => Assert.Equal(60, s.Data!.Items!.Count));
        Assert.All(resolved.Sections, s => Assert.Equal("/api/v1/items?cursor=abc", s.Data!.Source!.Next));
    }

    [Fact]
    public void The_transform_runs_once_per_sent_data_section_and_its_result_is_sent()
    {
        var document = Document($$"""
            {{ListSection("one", 2)}},
            { "id": "static", "block": { "type": "text", "v": 1, "props": { "text": "Info" } } },
            { "id": "single", "block": { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } }, "data": { "model": "ItemView", "item": { "id": "i1", "title": "Arrival" } } },
            {{ListSection("hidden", 1)}}
            """);
        document.Sections[3].AdminOnly();
        var transform = new MarkingTransform();

        var resolved = Resolve(document, Context(PrimitiveOnly()), transform);

        Assert.Equal(["ItemCard", "ItemView"], transform.Calls.Select(c => c.Model));
        Assert.Same(document.Sections[0].Data, transform.Calls[0]);
        Assert.Same(document.Sections[2].Data, transform.Calls[1]);
        Assert.All(resolved.Sections[0].Data!.Items!, e => Assert.True(e!["transformed"]!.GetValue<bool>()));
        Assert.True(resolved.Sections[2].Data!.Item!["transformed"]!.GetValue<bool>());
    }

    [Fact]
    public void Resolving_leaves_the_input_document_unchanged()
    {
        var document = Parse(ViewExamples.MovieDetail);
        document.Sections[1].Block.Children![2].WebUrl("https://www.youtube.com/watch?v=tFMo3UJ4B4g");
        var before = ViewJson.Serialize(document);

        var resolved = Resolve(document, Context(PrimitiveOnly(webEngine: false)), new MarkingTransform());

        Assert.Equal(before, ViewJson.Serialize(document));
        Assert.NotEqual(before, ViewJson.Serialize(resolved));
        Assert.Null(document.Sections[0].Data!.Item!["transformed"]);
    }

    [Fact]
    public void Annotations_never_reach_the_json()
    {
        var plain = Parse(ViewExamples.MovieDetail);
        var annotated = Parse(ViewExamples.MovieDetail);
        annotated.Sections[0].AdminOnly().StoreHidden();
        annotated.Sections[1].Block.Children![2].WebUrl("https://www.youtube.com/watch?v=tFMo3UJ4B4g").RequiresBrowser("/item/0193a1");
        annotated.Sections[1].Block.Children![0].Action!.AdminOnly();

        Assert.Equal(ViewJson.Serialize(plain), ViewJson.Serialize(annotated));
        var context = Context(Full(admin: true), userIsAdmin: true);
        Assert.Equal(ViewJson.Serialize(Resolve(plain, context)), ViewJson.Serialize(Resolve(annotated, context)));
    }

    [Fact]
    public void Annotations_survive_on_rebuilt_nodes()
    {
        var document = Document("""{ "id": "s", "block": { "type": "stack", "v": 1, "children": [ { "type": "hubRow", "v": 1, "children": [ { "type": "text", "v": 1, "props": { "text": "a" } } ] } ] } }""");
        document.Sections[0].StoreHidden();
        document.Sections[0].Block.Children![0].WebUrl("https://example.org/a");

        var resolved = Resolve(document, Context(PrimitiveOnly()));

        Assert.True(ViewAnnotations.Of(resolved.Sections[0])!.StoreHidden);
        Assert.Equal("list", resolved.Sections[0].Block.Children![0].Type);
        Assert.Equal("https://example.org/a", ViewAnnotations.Of(resolved.Sections[0].Block.Children![0])!.WebUrl!.AsString());
    }

    [Fact]
    public void Only_blocks_sections_and_actions_take_annotations()
    {
        Assert.Throws<ArgumentException>(() => new JsonObject().AdminOnly());
        Assert.Throws<ArgumentException>(() => new Block { Type = "text", V = 1 }.WebUrl(" "));
    }
}
