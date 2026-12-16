using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// The JSON shape of view documents (VIEWS.md 4 and 8.4): camelCase, null members left out except the always-written
/// <c>redirect</c>, <c>appearance.backdrop</c>, <c>source.next</c> and <c>source.etag</c>. The host serializes every
/// document with these options.
/// </summary>
public static class ViewJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    public static string Serialize(ViewDocument document) => JsonSerializer.Serialize(document, Options);

    /// <exception cref="JsonException">The JSON is no valid view document.</exception>
    public static ViewDocument Deserialize(string json) => Deserialize<ViewDocument>(json);

    /// <summary>Reads a part of the model; every refusal, a failed member check included, is a <see cref="JsonException"/>.</summary>
    /// <exception cref="JsonException">The JSON is no valid <typeparamref name="T"/>.</exception>
    public static T Deserialize<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException($"A {typeof(T).Name} is not null.");
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            throw new JsonException(e.Message, e);
        }
    }

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            AllowOutOfOrderMetadataProperties = true,
            RespectNullableAnnotations = true,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
