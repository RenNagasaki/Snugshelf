using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Notifications;

/// <summary>The kinds of the notification box (D155), each switchable per user.</summary>
public static class NotificationKinds
{
    public const string Recommendation = "recommendation";
    public const string RequestAvailable = "request-available";
    public const string EpisodeOnShelf = "episode-on-shelf";
    public const string EpisodeAired = "episode-aired";
    public const string YouTubeVideo = "youtube-video";

    public static IReadOnlyList<string> All { get; } = [Recommendation, RequestAvailable, EpisodeOnShelf, EpisodeAired, YouTubeVideo];
}

/// <summary>
/// A notification to create. <see cref="DedupeKey"/> is unique per user and kind: the same draft twice (also in
/// parallel) creates one row, and a deleted row is never revived.
/// </summary>
public sealed record NotificationDraft(
    Guid UserId,
    string Kind,
    string DedupeKey,
    JsonObject? Payload = null,
    Guid? TargetItemId = null,
    Guid? TargetLibraryId = null,
    DiscoverKind? TargetKind = null,
    CatalogueId? TargetCatalogueId = null,
    int? TargetAgeRating = null);

/// <summary>Creates notifications: checks the user's switch, inserts with the dedupe key, publishes the client event after the commit.</summary>
public interface INotificationPublisher
{
    /// <summary><c>true</c> when a new row was created.</summary>
    Task<bool> PublishAsync(NotificationDraft draft, CancellationToken cancellationToken);
}

/// <summary>The stored form of <c>User.NotificationPrefs</c>: <c>{ "off": [kinds] }</c>, unknown kinds dropped.</summary>
public static class NotificationPrefsJson
{
    public static IReadOnlySet<string> Off(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var off = JsonNode.Parse(json)?["off"]?.AsArray().Select(n => n?.GetValue<string>()).OfType<string>() ?? [];
            return off.Where(NotificationKinds.All.Contains).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary><c>null</c> when every kind is on.</summary>
    public static string? Serialize(IEnumerable<string> off)
    {
        var kinds = NotificationKinds.All.Where(off.Contains).ToList();
        return kinds.Count == 0 ? null : new JsonObject { ["off"] = new JsonArray([.. kinds.Select(k => (JsonNode?)k)]) }.ToJsonString();
    }
}
