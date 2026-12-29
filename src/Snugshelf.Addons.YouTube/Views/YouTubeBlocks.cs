using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.YouTube;

/// <summary>Blocks, calls and URLs the views of the addon share.</summary>
internal static class YouTubeBlocks
{
    private const string Api = "/api/v1/youtube/";

    public static ViewSection Section(string id, Block block, string? title = null, SectionData? data = null, IReadOnlyList<string>? staleOn = null, Block? empty = null) =>
        new()
        {
            Id = id,
            Title = title,
            Block = block,
            Data = data,
            StaleOn = staleOn,
            Empty = empty,
            A11y = title is null ? null : new SectionA11y { Heading = 2 },
        };

    public static Block Stack(params IReadOnlyList<Block> children) =>
        new() { Type = "stack", V = 1, Props = ValueMap.Of(("axis", "vertical")), Children = children };

    public static Block Text(string text, string style) =>
        new() { Type = "text", V = 1, Props = ValueMap.Of(("text", text), ("style", style)) };

    public static Block Button(string label, ViewAction action, string style, string? icon = null) =>
        new()
        {
            Type = "button",
            V = 1,
            Props = icon is null
                ? ValueMap.Of(("label", label), ("style", style))
                : ValueMap.Of(("label", label), ("icon", icon), ("style", style)),
            Action = action,
            A11y = new BlockA11y { Label = label },
        };

    /// <summary>A two-state button whose calls take URL and body from the entry's <c>view.actions</c>, which the host adds.</summary>
    public static Block Toggle(string label, string icon, string bind, string operation, string on, string off, string field) =>
        Button(label, new ToggleAction { Bind = bind, On = EntryCall(operation, on, field), Off = EntryCall(operation, off, field) }, "plain", icon);

    /// <summary>The URL of an operation below <c>/api/v1/youtube/</c>; a parameter without a value is left out.</summary>
    public static string Url(string path, params IEnumerable<(string Name, string? Value)> query)
    {
        var text = string.Join('&', query.Where(q => q.Value is not null).Select(q => $"{q.Name}={Uri.EscapeDataString(q.Value!)}"));
        return Api + path + (text.Length == 0 ? "" : "?" + text);
    }

    private static CallAction EntryCall(string operation, string name, string field) =>
        new()
        {
            Operation = operation,
            Method = "PUT",
            Url = PropValue.Bind($"view.actions.{name}.url"),
            Body = ValueMap.Of((field, PropValue.Bind($"view.actions.{name}.body.{field}"))),
        };
}
