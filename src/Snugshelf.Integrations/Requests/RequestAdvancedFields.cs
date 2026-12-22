using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snugshelf.Integrations.Requests;

/// <summary>
/// The advanced fields of the request API (decision 4 of plan <c>m8-ext-requests-managers</c>): the JSON object the core
/// packs from <c>qualityProfileId</c>, <c>rootFolderPath</c> and <c>tags</c> for the backend to validate, and reads back
/// for the request views and as the defaults of a target in the options. Each <c>null</c> = not set.
/// </summary>
public sealed record RequestAdvancedFields
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public int? QualityProfileId { get; init; }

    public string? RootFolderPath { get; init; }

    public IReadOnlyList<int>? Tags { get; init; }

    [JsonIgnore]
    public bool IsEmpty => QualityProfileId is null && RootFolderPath is null && Tags is null;

    public string Write() => JsonSerializer.Serialize(this, Options);

    /// <summary>Unreadable or empty JSON gives <c>null</c>.</summary>
    public static RequestAdvancedFields? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<RequestAdvancedFields>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
