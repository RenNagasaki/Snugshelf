using static Snugshelf.Server.Tests.Views.Resolution.ResolverKit;

namespace Snugshelf.Server.Tests.Views.Resolution;

/// <summary>
/// The optional <c>detailHeader</c> props <c>progress</c> and <c>caption</c> (VIEWS.md 6.6, additive under 7.2): kept
/// bindable for a client with the block, drawn as <c>progress</c> and caption <c>text</c> after the other texts by the
/// fallback.
/// </summary>
public sealed class DetailHeaderProgressTests
{
    private const string Header = """
        { "id": "header", "block": { "type": "detailHeader", "v": 1, "props": {
            "title": { "$bind": "title" }, "meta": { "$bind": "labels.meta" }, "poster": { "$bind": "view.poster" },
            "progress": 0.5, "caption": "Staffel 2 – Folge 3" } } }
        """;

    [Fact]
    public void A_primitive_only_client_gets_progress_and_caption_after_the_texts()
    {
        var resolved = Json(Resolve(Document(Header), Context(PrimitiveOnly())));

        AssertJson(
            """
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
              { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3" }, "a11y": { "decorative": true } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "title" }, "style": "title" } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.meta" }, "style": "secondary" } },
              { "type": "progress", "v": 1, "props": { "value": 0.5 } },
              { "type": "text", "v": 1, "props": { "text": "Staffel 2 – Folge 3", "style": "caption" } } ] }
            """,
            resolved["sections"]![0]!["block"]);
    }

    [Fact]
    public void Bound_progress_and_caption_stay_for_a_client_with_the_block_and_reach_the_fallback()
    {
        const string bound = """
            { "id": "header", "block": { "type": "detailHeader", "v": 1, "props": {
                "title": { "$bind": "title" }, "progress": { "$bind": "view.progress" }, "caption": { "$bind": "labels.caption" } } } }
            """;

        var full = Json(Resolve(Document(bound), Context(Full())));
        var primitive = Json(Resolve(Document(bound), Context(PrimitiveOnly())));

        AssertJson(
            """{ "title": { "$bind": "title" }, "progress": { "$bind": "view.progress" }, "caption": { "$bind": "labels.caption" } }""",
            full["sections"]![0]!["block"]!["props"]);
        AssertJson(
            """
            { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
              { "type": "text", "v": 1, "props": { "text": { "$bind": "title" }, "style": "title" } },
              { "type": "progress", "v": 1, "props": { "value": { "$bind": "view.progress" } } },
              { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.caption" }, "style": "caption" } } ] }
            """,
            primitive["sections"]![0]!["block"]);
    }

    [Fact]
    public void Without_progress_and_caption_the_fallback_is_unchanged()
    {
        const string plain = """
            { "id": "header", "block": { "type": "detailHeader", "v": 1, "props": { "title": { "$bind": "title" } } } }
            """;

        var resolved = Json(Resolve(Document(plain), Context(PrimitiveOnly())));

        AssertJson(
            """{ "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [ { "type": "text", "v": 1, "props": { "text": { "$bind": "title" }, "style": "title" } } ] }""",
            resolved["sections"]![0]!["block"]);
    }
}
