using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// Blocks and actions the Live TV, YouTube, link, about and settings views share (VIEWS.md 4.5, 5, 6.6). Form field
/// names are dot paths into the form's <c>values</c> (<c>playbackPrefs.audioLang</c>, <c>blocks.0.name</c>); a submit
/// sends the whole <c>values</c> object as the body.
/// </summary>
internal static class OtherBlocks
{
    public static CallAction Call(string operation, string method, string url, ValueMap? body = null, CallThen? then = null, ActionConfirm? confirm = null) =>
        new() { Operation = operation, Method = method, Url = SourceLink.Api(url), Body = body, Then = then, Confirm = confirm };

    public static SubmitAction Submit(string operation, string method, string url, CallThen? then = null) =>
        new() { Operation = operation, Method = method, Url = SourceLink.Api(url), Then = then };

    public static RefreshThen Refresh(params string[] sections) => new() { Sections = sections };

    public static ActionConfirm Destructive(string title, string confirmLabel, string? message = null) =>
        new() { Title = title, Message = message, ConfirmLabel = confirmLabel, Destructive = true };

    /// <summary>A form field; <paramref name="options"/> are value and label pairs, a <c>null</c> value stands for "none" (server default, original).</summary>
    public static Block Field(string type, string name, string label, string? help = null, IEnumerable<(string? Value, string Label)>? options = null,
        bool? required = null, int? maxLength = null, bool? secret = null, ValueMap? extra = null)
    {
        var props = new FieldProps { Name = name, Label = label, Help = help, Required = required, MaxLength = maxLength, Secret = secret };
        if (options is not null)
            extra = With(extra, "options", ViewBlocks.Options(options));
        return FormBlocks.Field(type, props, extra);
    }

    public static Block Form(IReadOnlyList<Block> children, JsonObject values, SubmitAction submit, string label)
    {
        var form = FormBlocks.Form(children, values, submit);
        return form with { Props = form.Props!.With("label", label), A11y = new BlockA11y { Label = label } };
    }

    public static Block Stack(string axis, IEnumerable<Block> children) =>
        new() { Type = "stack", V = 1, Props = ValueMap.Of(("axis", axis)), Children = [.. children] };

    /// <summary>One row of a static list: a title, an optional secondary line and its buttons.</summary>
    public static Block Row(string title, string? subtitle, params IEnumerable<Block> buttons) =>
        RowOf(ViewBlocks.Text(title, "body"), string.IsNullOrEmpty(subtitle) ? null : ViewBlocks.Text(subtitle, "secondary"), buttons);

    /// <summary>
    /// The item template of a list over a data source: the entry value at <paramref name="titlePath"/>, the one at
    /// <paramref name="subtitlePath"/> as a secondary line (absent per entry when empty) and the buttons, whose per-entry
    /// calls bind <c>view.actions</c> (<see cref="EntryActions"/>).
    /// </summary>
    public static Block BoundRow(string titlePath, string? subtitlePath, params IEnumerable<Block> buttons) =>
        RowOf(ViewBlocks.Text(PropValue.Bind(titlePath), "body"),
            subtitlePath is null ? null : ViewBlocks.Text(PropValue.Bind(subtitlePath), "secondary"), buttons);

    public static Block Group(string title, IEnumerable<Block> children, string? help = null)
    {
        var props = new List<KeyValuePair<string, PropValue>> { new("title", title) };
        if (help is not null)
            props.Add(new("help", help));
        return new Block { Type = "settingsGroup", V = 1, Props = new ValueMap(props), Children = [.. children] };
    }

    public static Block List(string type, IEnumerable<Block> children) => new() { Type = type, V = 1, Children = [.. children] };

    public static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)JsonValue.Create(v))]);

    private static Block RowOf(Block title, Block? subtitle, IEnumerable<Block> buttons)
    {
        var children = new List<Block> { title };
        if (subtitle is not null)
            children.Add(subtitle);
        var row = buttons.ToList();
        if (row.Count > 0)
            children.Add(Stack("horizontal", row));
        return Stack("vertical", children);
    }

    private static ValueMap With(ValueMap? map, string name, PropValue value) => (map ?? ValueMap.Empty).With(name, value);
}
