using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Server.Views.Engine.Blocks;

/// <summary>
/// Section data from the same records the source operation answers with (VIEWS.md 4.4: an inline page and a fetched
/// page are interchangeable): serialized with the host JSON options, so field names and enum values equal the raw answer.
/// Labels, <c>view</c> and the store policy come later, from the resolver's data transform.
/// </summary>
public sealed class ViewModels(IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> options)
{
    private JsonSerializerOptions Json => options.Value.SerializerOptions;

    public JsonObject Object<T>(T value)
        where T : notnull =>
        JsonSerializer.SerializeToNode(value, Json)?.AsObject() ?? throw new ArgumentException("The value is no JSON object.", nameof(value));

    public JsonArray Array<T>(IEnumerable<T> values)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(values);
        return new JsonArray([.. values.Select(v => (JsonNode?)Object(v))]);
    }

    /// <summary>A list section's data: <paramref name="model"/> entries, the first page inline (at most 60), and the source.</summary>
    public SectionData List<T>(string model, IEnumerable<T> items, DataSource source)
        where T : notnull =>
        new() { Model = model, Items = Array(items.Take(Resolution.ViewResolver.MaxInlineEntries)), Source = source };

    /// <summary>A single-object section's data.</summary>
    public SectionData Single<T>(string model, T item, DataSource source)
        where T : notnull =>
        new() { Model = model, Item = Object(item), Source = source };
}
