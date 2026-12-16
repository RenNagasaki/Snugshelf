using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.Tests.Views;

public sealed class ViewDocumentJsonTests
{
    public static TheoryData<string> Examples() => new()
    {
        { ViewExamples.Home },
        { ViewExamples.LibraryShelf },
        { ViewExamples.MovieDetail },
        { ViewExamples.Requests },
    };

    [Theory]
    [MemberData(nameof(Examples))]
    public void A_VIEWS_md_example_round_trips(string json)
    {
        var written = JsonNode.Parse(ViewJson.Serialize(ViewJson.Deserialize(json)));

        var expected = WithoutOmittedNulls(JsonNode.Parse(json)!.AsObject());
        Assert.True(JsonNode.DeepEquals(expected, written), $"expected {expected.ToJsonString()}\nwritten  {written!.ToJsonString()}");
    }

    [Fact]
    public void The_home_example_reads_into_typed_members()
    {
        var document = ViewJson.Deserialize(ViewExamples.Home);

        var continueWatching = document.Sections[1];
        var engine = Assert.IsType<EngineAction>(continueWatching.Block.Item!.Action);
        Assert.Equal(
            (ViewKind.Page, (string?)null, (string?)"#c46a2b", 2, (int?)2, "video-player", "id", (string?)"\"h1\""),
            (document.Kind, document.Redirect, document.Appearance.Accent, document.Sections.Count, continueWatching.A11y?.Heading,
             engine.Engine, Assert.IsType<Binding>(engine.Params["itemId"]).Path.Value, continueWatching.Data!.Source!.Etag));
    }

    [Fact]
    public void The_movie_detail_example_keeps_its_single_item_and_toggle()
    {
        var document = ViewJson.Deserialize(ViewExamples.MovieDetail);

        var header = document.Sections[0];
        var toggle = Assert.IsType<ToggleAction>(document.Sections[1].Block.Children![1].Action);
        Assert.Equal(
            ("0193a1", (JsonArray?)null, "userState.watched", "/api/v1/items/0193a1/state", "PUT", "/api/v1/images/0193f1?st=..."),
            (header.Data!.Item!["id"]!.GetValue<string>(), header.Data.Items, toggle.Bind.Value, toggle.On.Url.AsString(), toggle.Off.Method,
             document.Appearance.Backdrop!.Url));
    }

    [Fact]
    public void Always_written_members_are_null_and_other_null_members_are_omitted()
    {
        var document = new ViewDocument
        {
            Format = 1,
            Route = "requests",
            Lang = "en",
            Kind = ViewKind.Page,
            Sections =
            [
                new ViewSection
                {
                    Id = "mine",
                    Block = new Block { Type = "list", V = 1 },
                    Data = new SectionData { Model = "RequestView", Items = [], Source = new DataSource { Operation = "listRequests", Url = "/api/v1/requests" } },
                },
            ],
        };

        Assert.Equal(
            """{"format":1,"route":"requests","lang":"en","kind":"page","redirect":null,"appearance":{"backdrop":null},"sections":[{"id":"mine","block":{"type":"list","v":1},"data":{"model":"RequestView","items":[],"source":{"operation":"listRequests","url":"/api/v1/requests","next":null,"etag":null}}}],"toolbar":[]}""",
            ViewJson.Serialize(document));
    }

    [Fact]
    public void Section_title_focus_and_stale_selectors_are_written_when_set()
    {
        var section = new ViewSection
        {
            Id = "actions",
            Title = "Actions",
            Block = new Block { Type = "stack", V = 1 },
            StaleOn = ["item-state:0193a1"],
            Empty = new Block { Type = "text", V = 1, Props = ValueMap.Of(("text", "Nothing")) },
            A11y = new SectionA11y { Heading = 2 },
            Focus = SectionFocus.Initial,
        };

        Assert.Equal(
            """{"id":"actions","title":"Actions","block":{"type":"stack","v":1},"staleOn":["item-state:0193a1"],"empty":{"type":"text","v":1,"props":{"text":"Nothing"}},"a11y":{"heading":2},"focus":"initial"}""",
            JsonSerializer.Serialize(section, ViewJson.Options));
    }

    [Theory]
    [InlineData(ViewKind.Page, "page")]
    [InlineData(ViewKind.Tabs, "tabs")]
    [InlineData(ViewKind.Form, "form")]
    [InlineData(ViewKind.Sheet, "sheet")]
    public void Kind_is_written_in_lower_case(ViewKind kind, string expected) =>
        Assert.Equal($"\"{expected}\"", JsonSerializer.Serialize(kind, ViewJson.Options));

    [Fact]
    public void An_unknown_kind_is_refused() =>
        Assert.Throws<JsonException>(() => ViewJson.Deserialize("""{"format":1,"route":"x","lang":"de","kind":"popup","redirect":null}"""));

    [Fact]
    public void A_document_without_route_is_refused() =>
        Assert.Throws<JsonException>(() => ViewJson.Deserialize("""{"format":1,"lang":"de","kind":"page"}"""));

    [Fact]
    public void A_section_carries_items_or_item_not_both()
    {
        Assert.Throws<ArgumentException>(() => new SectionData { Model = "ItemCard", Items = [], Item = [] });
        Assert.Throws<ArgumentException>(() => new SectionData { Model = "ItemCard", Item = [], Items = [] });
    }

    [Fact]
    public void A_section_with_items_and_item_is_refused_on_read() =>
        Assert.Throws<JsonException>(() => ViewJson.Deserialize(
            """{"format":1,"route":"x","lang":"de","kind":"page","sections":[{"id":"s","block":{"type":"list","v":1},"data":{"model":"ItemCard","items":[],"item":{}}}]}"""));

    [Theory]
    [InlineData("/items")]
    [InlineData("https://example.org/api/v1/items")]
    [InlineData("/api/v2/items")]
    public void A_source_url_outside_api_v1_is_refused(string url)
    {
        Assert.Throws<ArgumentException>(() => new DataSource { Operation = "listItems", Url = url });
        Assert.Throws<ArgumentException>(() => new DataSource { Operation = "listItems", Url = "/api/v1/items", Next = url });
    }

    [Fact]
    public void Unknown_props_are_kept_in_order_on_read()
    {
        const string json = """{"type":"hubRow","v":2,"props":{"future":{"nested":[1,2]},"style":"landscape","later":null}}""";

        var block = JsonSerializer.Deserialize<Block>(json, ViewJson.Options)!;

        Assert.Equal(["future", "style", "later"], block.Props!.Keys);
        Assert.Equal(json, JsonSerializer.Serialize(block, ViewJson.Options));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Decorative_round_trips(bool decorative)
    {
        var json = """{"type":"image","v":1,"props":{"url":{"$bind":"view.poster"}},"a11y":{"decorative":""" + (decorative ? "true" : "false") + "}}";

        var block = JsonSerializer.Deserialize<Block>(json, ViewJson.Options)!;

        Assert.Equal((decorative, json), (block.A11y!.Decorative, JsonSerializer.Serialize(block, ViewJson.Options)));
    }

    [Fact]
    public void A11y_members_are_written_by_name()
    {
        var block = new Block { Type = "icon", V = 1, A11y = new BlockA11y { Label = "Search", Role = "button", Hint = "Opens search" } };

        Assert.Equal(
            """{"type":"icon","v":1,"a11y":{"label":"Search","role":"button","hint":"Opens search"}}""",
            JsonSerializer.Serialize(block, ViewJson.Options));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_block_version_below_1_is_refused(int v) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Block { Type = "text", V = v });

    private static JsonObject WithoutOmittedNulls(JsonObject document)
    {
        var copy = document.DeepClone().AsObject();
        Strip(copy, keep: ["redirect"]);
        Strip(copy["appearance"]!.AsObject(), keep: ["backdrop"]);
        foreach (var section in copy["sections"]!.AsArray().Select(s => s!.AsObject()))
        {
            Strip(section, keep: []);
            if (section["data"] is JsonObject data)
            {
                Strip(data, keep: []);
                if (data["source"] is JsonObject source)
                    Strip(source, keep: ["next", "etag"]);
            }
        }

        return copy;
    }

    private static void Strip(JsonObject node, string[] keep)
    {
        foreach (var name in node.Where(p => p.Value is null && !keep.Contains(p.Key)).Select(p => p.Key).ToList())
            node.Remove(name);
    }
}
