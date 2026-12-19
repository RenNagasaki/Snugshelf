using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// The data of a section (VIEWS.md 4.4): <see cref="Model"/> names the component schema of the entries, the first page
/// comes inline as <see cref="Items"/> (list) or <see cref="Item"/> (single object, never both), the rest through
/// <see cref="Source"/>. The JSON nodes are shared, not copied: treat them as read-only and clone before changing.
/// </summary>
public sealed record SectionData
{
    public required string Model { get; init => field = ActionValues.NonEmpty(value, nameof(Model)); }

    public JsonArray? Items
    {
        get;
        init
        {
            if (value is not null && Item is not null)
                throw new ArgumentException("A section carries either 'items' or 'item'.", nameof(Items));
            field = value;
        }
    }

    public JsonObject? Item
    {
        get;
        init
        {
            if (value is not null && Items is not null)
                throw new ArgumentException("A section carries either 'items' or 'item'.", nameof(Item));
            field = value;
        }
    }

    public DataSource? Source { get; init; }
}

/// <summary>
/// The public operation a section's data comes from: <see cref="Url"/> with every parameter set, <see cref="Next"/> the
/// cursor URL of the next page, <see cref="Etag"/> for <c>If-None-Match</c>. <see cref="Next"/> and <see cref="Etag"/>
/// are always written, as <c>null</c> when empty.
/// </summary>
public sealed record DataSource
{
    public required string Operation { get; init => field = ActionValues.NonEmpty(value, nameof(Operation)); }

    public required string Url { get; init => field = ActionValues.ApiUrl(value, nameof(Url)).AsString()!; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Next { get; init => field = value is null ? null : ActionValues.ApiUrl(value, nameof(Next)).AsString(); }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Etag { get; init; }
}
