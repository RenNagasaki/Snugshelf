using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Resolution;

/// <summary>
/// The fallback trees of the semantic blocks of VIEWS.md 6.6. Each builder maps the block's props onto the fallback's
/// props (bindings stay bindings) and keeps its action and a11y at the root; the resolver resolves the result again.
/// A prop a card draws by convention (poster, title, subtitle) is bound to the entry's field when the block leaves it out.
/// </summary>
internal static class BlockFallbacks
{
    public static Block Navigation(Block block) => Rename(block, "list");

    public static Block Hero(Block block) => Rename(block, "hubRow");

    public static Block HubRow(Block block) => Rename(block, "list");

    public static Block PosterGrid(Block block) => Rename(block, "grid");

    public static Block ActionBar(Block block) => Rename(block, "stack", ValueMap.Of(("axis", "horizontal")));

    public static Block VersionPicker(Block block) => Rename(block, "select");

    public static Block SeasonPicker(Block block) => Rename(block, "tabs");

    public static Block RatingControl(Block block) => Rename(block, "select");

    public static Block SearchField(Block block) => Rename(block, "textField");

    public static Block RequestForm(Block block) => Rename(block, FormBlocks.FormType);

    public static Block QrSignIn(Block block) => Rename(block, FormBlocks.FormType);

    public static Block PlaylistRow(Block block) => Rename(block, "list");

    public static Block LanguagePicker(Block block) => Rename(block, "select");

    public static Block SortableList(Block block) => Rename(block, "list");

    /// <summary><c>tabs</c> (props <c>selected</c>, <c>tabs</c> of <c>key</c>, <c>label</c>, <c>route</c>) as a row of buttons replacing the route.</summary>
    public static Block Tabs(Block block)
    {
        var selected = Prop(block, "selected")?.AsString();
        var buttons = new List<Block>();
        foreach (var tab in LiteralArray(block, "tabs").OfType<JsonObject>())
        {
            var label = StringMember(tab, "label");
            var route = StringMember(tab, "route");
            if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(route))
                continue;
            buttons.Add(new Block
            {
                Type = "button",
                V = 1,
                Props = ValueMap.Of(("label", label), ("style", StringMember(tab, "key") == selected && selected is not null ? "primary" : "secondary")),
                Action = new NavigateAction { Route = route, Replace = true },
                A11y = new BlockA11y { Label = label },
            });
        }

        return Stack("horizontal", buttons, block);
    }

    /// <summary>A card: image (poster, or backdrop for the wide styles), title, subtitle, then progress and badge when set.</summary>
    public static Block ItemCard(Block block)
    {
        var wide = Prop(block, "style")?.AsString() is "backdrop" or "landscape";
        var title = Prop(block, "title") ?? Bind("title");
        var children = new List<Block>
        {
            Image(Prop(block, "image") ?? Bind(wide ? "view.backdrop" : "view.poster"), wide ? "16:9" : "2:3", title),
            Text(title, "body", maxLines: 2),
            Text(Prop(block, "subtitle") ?? Bind("labels.subtitle"), "secondary", maxLines: 1),
        };
        if (Prop(block, "progress") is { } progress)
            children.Add(Primitive("progress", ValueMap.Of(("value", progress))));
        if (Prop(block, "badge") is { } badge)
            children.Add(Primitive("badge", ValueMap.Of(("text", badge))));
        return Stack("vertical", children, block);
    }

    /// <summary>One <c>select</c> for the sort (<c>sort</c>, <c>sortLabel</c>, <c>sortOptions</c>) and one per entry of <c>filters</c> (<c>name</c>, <c>label</c>, <c>options</c>, <c>value</c>).</summary>
    public static Block FilterBar(Block block)
    {
        var selects = new List<Block>();
        if (Prop(block, "sortOptions") is LiteralValue { Value: JsonArray } sortOptions)
            selects.Add(Select("sort", Prop(block, "sortLabel"), sortOptions, Prop(block, "sort")));
        foreach (var filter in LiteralArray(block, "filters").OfType<JsonObject>())
        {
            if (StringMember(filter, "name") is not { Length: > 0 } name || filter["options"] is not JsonArray options)
                continue;
            selects.Add(Select(name, Optional(StringMember(filter, "label")), PropValue.Literal(options), filter["value"] is { } value ? PropValue.Literal(value) : null));
        }

        return Stack("horizontal", selects, block);
    }

    /// <summary>Poster (or backdrop) image, title, subtitle, meta line, overview, progress and caption, each only when set.</summary>
    public static Block DetailHeader(Block block)
    {
        var children = new List<Block>();
        if (Prop(block, "poster") is { } poster)
            children.Add(Image(poster, "2:3"));
        else if (Prop(block, "backdrop") is { } backdrop)
            children.Add(Image(backdrop, "16:9"));
        AddText(children, Prop(block, "title"), "title");
        AddText(children, Prop(block, "subtitle"), "headline");
        AddText(children, Prop(block, "meta"), "secondary");
        AddText(children, Prop(block, "overview"), "body");
        if (Prop(block, "progress") is { } progress)
            children.Add(Primitive("progress", ValueMap.Of(("value", progress))));
        AddText(children, Prop(block, "caption"), "caption");
        return Stack("vertical", children, block);
    }

    /// <summary>A <c>list</c> whose template is the given one or a wide card with progress.</summary>
    public static Block EpisodeList(Block block) =>
        Rename(block, "list") with { Item = block.Item ?? Card(ValueMap.Of(("style", "landscape"), ("progress", Bind("view.progress")))) };

    /// <summary>A <c>hubRow</c> whose template is the given one or a person card (name, role, photo) opening the person.</summary>
    public static Block CastRow(Block block) =>
        Rename(block, "hubRow") with
        {
            Item = block.Item ?? Card(
                ValueMap.Of(("title", Bind("name")), ("subtitle", Bind("role")), ("image", Bind("view.poster"))),
                new NavigateAction { Route = Bind("view.route") }),
        };

    /// <summary>
    /// A <c>list</c> of author and text per review. The block's own template holds the per-entry actions (report,
    /// block user, guideline 1.2) and stays under the texts, so no client loses them.
    /// </summary>
    public static Block ReviewList(Block block)
    {
        var children = new List<Block> { Text(Bind("author.name"), "headline"), Text(Bind("text"), "body") };
        if (block.Item is not null)
            children.Add(block.Item);
        return Rename(block, "list") with { Item = Stack("vertical", children) };
    }

    /// <summary>An <c>itemCard</c>: title, status as subtitle, quality as badge (defaults: the entry's title and labels).</summary>
    public static Block RequestCard(Block block) =>
        Card(Map(
                ("title", Prop(block, "title") ?? Bind("title")),
                ("subtitle", Prop(block, "status") ?? Bind("labels.status")),
                ("image", Prop(block, "poster")),
                ("progress", Prop(block, "progress")),
                ("badge", Prop(block, "quality") ?? Bind("labels.quality"))),
            block.Action,
            block.A11y);

    /// <summary>A <c>detailHeader</c>: photo as poster, name as title, known-for as meta, biography as overview.</summary>
    public static Block PersonHeader(Block block) =>
        new()
        {
            Type = "detailHeader",
            V = 1,
            Props = Map(
                ("title", Prop(block, "name")),
                ("meta", Prop(block, "knownFor")),
                ("overview", Prop(block, "biography")),
                ("poster", Prop(block, "photo"))),
            Action = block.Action,
            A11y = block.A11y,
        };

    /// <summary>Icon (<c>icon</c> with <c>iconLabel</c>), text and time in a row.</summary>
    public static Block NotificationItem(Block block)
    {
        var children = new List<Block>();
        if (Icon(Prop(block, "icon")?.AsString(), Prop(block, "iconLabel")?.AsString()) is { } icon)
            children.Add(icon);
        AddText(children, Prop(block, "text"), "body");
        AddText(children, Prop(block, "time"), "caption");
        return Stack("horizontal", children, block);
    }

    /// <summary>A <c>list</c> whose template is the given one or a channel tile.</summary>
    public static Block GuideGrid(Block block) =>
        Rename(block, "list") with { Item = block.Item ?? new Block { Type = "channelTile", V = 1 } };

    /// <summary>Logo, name, current program and progress (defaults: the entry's image and name).</summary>
    public static Block ChannelTile(Block block)
    {
        var children = new List<Block>
        {
            Image(Prop(block, "logo") ?? Bind("view.poster"), "1:1"),
            Text(Prop(block, "name") ?? Bind("name"), "headline"),
        };
        AddText(children, Prop(block, "program"), "secondary");
        if (Prop(block, "progress") is { } progress)
            children.Add(Primitive("progress", ValueMap.Of(("value", progress))));
        return Stack("vertical", children, block);
    }

    /// <summary>Title (default: the played item's title), subtitle and time of a play event.</summary>
    public static Block HistoryRow(Block block)
    {
        var children = new List<Block> { Text(Prop(block, "title") ?? Bind("item.title"), "body") };
        AddText(children, Prop(block, "subtitle"), "secondary");
        AddText(children, Prop(block, "time"), "caption");
        return Stack("vertical", children, block);
    }

    /// <summary>Title and help text above the group's fields.</summary>
    public static Block SettingsGroup(Block block)
    {
        var children = new List<Block>();
        AddText(children, Prop(block, "title"), "headline");
        AddText(children, Prop(block, "help"), "secondary");
        children.AddRange(block.Children ?? []);
        return Stack("vertical", children, block);
    }

    /// <summary>Icon (labelled with the title), title, text and one button carrying the block's action (<c>actionLabel</c>).</summary>
    public static Block EmptyState(Block block)
    {
        var title = Prop(block, "title");
        var children = new List<Block>();
        if (Icon(Prop(block, "icon")?.AsString(), title?.AsString()) is { } icon)
            children.Add(icon);
        AddText(children, title, "headline");
        AddText(children, Prop(block, "text"), "secondary");
        var label = Prop(block, "actionLabel")?.AsString() ?? block.A11y?.Label;
        if (block.Action is not null && label is not null)
        {
            children.Add(new Block
            {
                Type = "button",
                V = 1,
                Props = ValueMap.Of(("label", label), ("style", "primary")),
                Action = block.Action,
                A11y = new BlockA11y { Label = label },
            });
        }

        return Stack("vertical", children, block) with { Action = null };
    }

    private static Block Rename(Block block, string type, ValueMap? props = null) =>
        new()
        {
            Type = type,
            V = 1,
            Props = props ?? block.Props,
            Children = block.Children,
            Item = block.Item,
            Action = block.Action,
            A11y = block.A11y,
        };

    private static Block Stack(string axis, IReadOnlyList<Block> children, Block? original = null) =>
        new()
        {
            Type = "stack",
            V = 1,
            Props = ValueMap.Of(("axis", axis)),
            Children = children,
            Action = original?.Action,
            A11y = original?.A11y,
        };

    private static Block Card(ValueMap props, ViewAction? action = null, BlockA11y? a11y = null) =>
        new() { Type = "itemCard", V = 1, Props = props, Action = action, A11y = a11y };

    private static Block Primitive(string type, ValueMap props) => new() { Type = type, V = 1, Props = props };

    private static Block Image(PropValue url, string aspect, PropValue? placeholder = null) =>
        new()
        {
            Type = "image",
            V = 1,
            Props = Map(("url", url), ("aspect", aspect), ("placeholder", placeholder)),
            A11y = new BlockA11y { Decorative = true },
        };

    private static Block Text(PropValue text, string style, int? maxLines = null) =>
        Primitive("text", Map(("text", text), ("style", style), ("maxLines", maxLines is { } lines ? (PropValue)lines : null)));

    private static void AddText(List<Block> children, PropValue? text, string style)
    {
        if (text is not null)
            children.Add(Text(text, style));
    }

    private static Block? Icon(string? name, string? label) =>
        string.IsNullOrEmpty(name) || string.IsNullOrEmpty(label)
            ? null
            : Primitive("icon", ValueMap.Of(("name", name), ("label", label)));

    private static Block Select(string name, PropValue? label, PropValue options, PropValue? value) =>
        Primitive("select", Map(("name", name), ("label", label), ("options", options), ("value", value)));

    private static PropValue? Optional(string? value) => value is null ? null : (PropValue)value;

    private static Binding Bind(string path) => PropValue.Bind(path);

    private static PropValue? Prop(Block block, string name) =>
        block.Props is not null && block.Props.TryGetValue(name, out var value) ? value : null;

    private static IEnumerable<JsonNode?> LiteralArray(Block block, string name) =>
        Prop(block, name) is LiteralValue { Value: JsonArray array } ? array : [];

    private static string? StringMember(JsonObject node, string name) =>
        node[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static ValueMap Map(params ReadOnlySpan<(string Name, PropValue? Value)> entries)
    {
        var list = new List<KeyValuePair<string, PropValue>>(entries.Length);
        foreach (var (name, value) in entries)
        {
            if (value is not null)
                list.Add(new(name, value));
        }

        return new ValueMap(list);
    }
}
