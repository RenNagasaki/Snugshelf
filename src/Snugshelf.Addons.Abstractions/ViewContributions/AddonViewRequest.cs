using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.ViewContributions;

/// <summary>
/// What a view contribution builds from (contract 1.3.0): the viewer every query filters with, whether admin content may
/// be shown, the request language, the chosen format, the route with its parameter values and own query, the slot of a
/// slot section, and for item and library views the <c>getItem</c>/<c>getLibrary</c> answer the host already loaded for
/// this viewer. Built by the host; the JSON nodes are shared, treat them as read-only.
/// </summary>
public sealed record AddonViewRequest
{
    private static readonly IReadOnlyDictionary<string, string> NoValues = new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoQuery = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    public required AddonViewer Viewer { get; init => field = value ?? throw new ArgumentNullException(nameof(Viewer)); }

    public Guid UserId => Viewer.UserId;

    /// <summary>True only for an admin whose client reports the admin capability: admin sections are sent then and only then.</summary>
    public required bool AdminView { get; init; }

    /// <summary>The request language (<c>de</c>, <c>en</c>, ...).</summary>
    public required string Language { get; init => field = NonEmpty(value, nameof(Language)); }

    /// <summary>The view format major the host chose (<see cref="ViewDocument.Format"/>).</summary>
    public required int Format
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    }

    /// <summary>The whole route value including its own query, as the document's <see cref="ViewDocument.Route"/> repeats it.</summary>
    public required string Route { get; init => field = NonEmpty(value, nameof(Route)); }

    /// <summary>The values of the route pattern's parameters (an item or library view: <c>id</c>).</summary>
    public IReadOnlyDictionary<string, string> Values { get; init => field = value ?? throw new ArgumentNullException(nameof(Values)); } = NoValues;

    /// <summary>The route's own query parameters.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Query { get; init => field = value ?? throw new ArgumentNullException(nameof(Query)); } = NoQuery;

    /// <summary>The slot (<see cref="ViewSlots"/>) of a slot section, else <c>null</c>.</summary>
    public string? Slot { get; init; }

    /// <summary>The item as <c>getItem</c> answers it to this viewer: item views and item slots.</summary>
    public JsonObject? Item { get; init; }

    /// <summary>The library as <c>getLibrary</c> answers it to this viewer: library views and tabs.</summary>
    public JsonObject? Library { get; init; }

    /// <summary>The route parameter <paramref name="name"/> as a GUID, <c>null</c> when absent or no GUID.</summary>
    public Guid? Id(string name = "id") =>
        Values.TryGetValue(name, out var text) && Guid.TryParseExact(text, "D", out var id) ? id : null;

    /// <summary>The single value of the route query parameter <paramref name="name"/>, <c>null</c> when absent or repeated.</summary>
    public string? QueryValue(string name) => Query.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    /// <summary>A new document for this request: format, route and language set, no redirect.</summary>
    public ViewDocument Document(string? title, ViewKind kind, IReadOnlyList<ViewSection> sections, IReadOnlyList<Block>? toolbar = null) =>
        new()
        {
            Format = Format,
            Route = Route,
            Lang = Language,
            Title = title,
            Kind = kind,
            Sections = sections,
            Toolbar = toolbar ?? [],
        };

    private static string NonEmpty(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        return value;
    }
}
