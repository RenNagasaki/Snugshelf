using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Views.Engine.Blocks;

/// <summary>
/// Common blocks of the core views (VIEWS.md 4, 6.6), all in version 1 of the block catalogue. Texts are server texts
/// the caller passes in; accessible names are set from the visible label (the engine's <see cref="A11yDefaults"/> fills
/// what a builder leaves out).
/// </summary>
public static class ViewBlocks
{
    public const string RouteBinding = "view.route";

    /// <summary>
    /// The card template of a list block: an <c>itemCard</c> bound to the entry's <c>title</c> (its accessible name),
    /// <c>labels.subtitle</c> and <c>view.poster</c> (or <c>view.backdrop</c> for the wide styles), opening the entry's
    /// own view (<c>view.route</c>). <paramref name="extra"/> props come after (for example <c>progress</c>).
    /// </summary>
    public static Block ItemCard(string? style = null, ValueMap? extra = null, ViewAction? action = null)
    {
        var props = new List<KeyValuePair<string, PropValue>>
        {
            new("title", PropValue.Bind("title")),
            new("subtitle", PropValue.Bind("labels.subtitle")),
            new("image", PropValue.Bind(style is "backdrop" or "landscape" ? "view.backdrop" : "view.poster")),
        };
        if (style is not null)
            props.Add(new("style", style));
        if (extra is not null)
            props.AddRange(extra.Where(p => props.All(e => e.Key != p.Key)));
        return new Block
        {
            Type = "itemCard",
            V = 1,
            Props = new ValueMap(props),
            Action = action ?? new NavigateAction { Route = PropValue.Bind(RouteBinding) },
        };
    }

    /// <summary>A <c>hubRow</c>, <c>posterGrid</c>, <c>list</c> or other list block over <paramref name="item"/>.</summary>
    public static Block ListOf(string type, Block item, ValueMap? props = null) =>
        new() { Type = type, V = 1, Props = props, Item = item };

    /// <summary>
    /// The <c>emptyState</c> of a section (VIEWS.md 6.6): an icon labelled with the title, the title, a text and at most
    /// one action with its label.
    /// </summary>
    public static Block EmptyState(string title, string? text = null, string? icon = null, ViewAction? action = null, string? actionLabel = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if ((action is null) != (actionLabel is null))
            throw new ArgumentException("An empty state's action and its label come together.", nameof(actionLabel));
        var props = new List<KeyValuePair<string, PropValue>> { new("title", title) };
        if (text is not null)
            props.Add(new("text", text));
        if (icon is not null)
            props.Add(new("icon", icon));
        if (actionLabel is not null)
            props.Add(new("actionLabel", actionLabel));
        return new Block { Type = "emptyState", V = 1, Props = new ValueMap(props), Action = action, A11y = actionLabel is null ? null : new BlockA11y { Label = actionLabel } };
    }

    /// <summary><c>{ value, label }</c> options of a select prop; a <c>null</c> value stands for "none" (server default, original).</summary>
    public static JsonArray Options(IEnumerable<(string? Value, string Label)> options) =>
        new([.. options.Select(o => (JsonNode)new JsonObject { ["value"] = o.Value, ["label"] = o.Label })]);

    /// <summary>A <c>button</c> with a label (its accessible name), an optional icon and style.</summary>
    public static Block Button(string label, ViewAction action, string? icon = null, string? style = null, ValueMap? extra = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(action);
        var props = new List<KeyValuePair<string, PropValue>> { new("label", label) };
        if (icon is not null)
            props.Add(new("icon", icon));
        if (style is not null)
            props.Add(new("style", style));
        if (extra is not null)
            props.AddRange(extra);
        return new Block { Type = "button", V = 1, Props = new ValueMap(props), Action = action, A11y = new BlockA11y { Label = label } };
    }

    /// <summary>The toolbar button that opens <c>search</c> (icon <c>search</c>, labelled "Search").</summary>
    public static Block SearchButton(IServerTexts texts, string language)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return Button(texts.Format(language, TextKeys.ViewSearch), new NavigateAction { Route = "search" }, icon: "search");
    }

    public static Block Text(PropValue text, string? style = null, int? maxLines = null)
    {
        var props = new List<KeyValuePair<string, PropValue>> { new("text", text) };
        if (style is not null)
            props.Add(new("style", style));
        if (maxLines is { } lines)
            props.Add(new("maxLines", lines));
        return new Block { Type = "text", V = 1, Props = new ValueMap(props) };
    }

    /// <summary>
    /// A section; <paramref name="staleOn"/> gets <c>user-language</c> added by the engine anyway, and a section title
    /// gets heading level 2 unless <paramref name="heading"/> says otherwise.
    /// </summary>
    public static ViewSection Section(string id, Block block, string? title = null, SectionData? data = null, IReadOnlyList<string>? staleOn = null,
        Block? empty = null, int? heading = null, SectionFocus? focus = null) =>
        new()
        {
            Id = id,
            Title = title,
            Block = block,
            Data = data,
            StaleOn = staleOn,
            Empty = empty,
            A11y = title is null && heading is null ? null : new SectionA11y { Heading = heading ?? 2 },
            Focus = focus,
        };

    /// <summary>The camel-case name an enum value has in the API (query values, JSON).</summary>
    public static string ApiName<T>(T value)
        where T : struct, Enum =>
        System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
