using System.Globalization;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>Blocks and values the browse views share.</summary>
public static class BrowseBlocks
{
    /// <summary>
    /// A card template over entries whose title is not at <c>title</c> (collections: <c>name</c>, people: <c>name</c>),
    /// with the entry's <c>labels.subtitle</c> and <c>view.poster</c>, opening <c>view.route</c>.
    /// </summary>
    public static Block Card(string titlePath, ValueMap? extra = null)
    {
        var props = new List<KeyValuePair<string, PropValue>>
        {
            new("title", PropValue.Bind(titlePath)),
            new("subtitle", PropValue.Bind("labels.subtitle")),
            new("image", PropValue.Bind("view.poster")),
        };
        if (extra is not null)
            props.AddRange(extra);
        return new Block { Type = "itemCard", V = 1, Props = new ValueMap(props), Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) } };
    }

    /// <summary>A section that shows only <paramref name="empty"/> (a view without anything to list).</summary>
    public static ViewSection EmptySection(string id, Block empty) =>
        ViewBlocks.Section(id, empty);

    /// <summary>An integer route query value, <c>null</c> when absent or not a number.</summary>
    public static int? Int(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>A GUID route query value, <c>null</c> when absent or malformed.</summary>
    public static Guid? Guid(string? value) =>
        System.Guid.TryParseExact(value, "D", out var id) ? id : null;

    /// <summary>A route with its own query (<c>surprise?seed=1</c>); empty query values are left out.</summary>
    public static string Route(string path, params ReadOnlySpan<(string Name, object? Value)> query) =>
        SourceLink.WithQuery(path, SourceLink.Query(query));
}
