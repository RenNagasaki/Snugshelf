using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Notifications;

/// <summary>
/// The core kinds of the notification box (D155), each switchable per user. Which kinds are valid at a moment is
/// <see cref="INotificationKinds"/> (core kinds plus the kinds of available addons, D168).
/// </summary>
public static class NotificationKinds
{
    public const string Recommendation = "recommendation";
    public const string RequestAvailable = "request-available";
    public const string EpisodeOnShelf = "episode-on-shelf";
    public const string EpisodeAired = "episode-aired";
    public const string FeedEntry = "feed-entry";
    public const string YouTubeVideo = "youtube-video";

    /// <summary>The core kinds in the order the registry lists them; <c>youtube-video</c> stays core until the YouTube addon plan.</summary>
    public static IReadOnlyList<string> Core { get; } = [Recommendation, RequestAvailable, EpisodeOnShelf, EpisodeAired, FeedEntry, YouTubeVideo];
}

/// <summary>
/// The registry of notification kinds (D168): the core kinds in <see cref="NotificationKinds.Core"/> order, then the
/// kinds <c>&lt;addonId&gt;:&lt;name&gt;</c> of the addons available now, by addon id and registration order. A kind
/// outside it is refused by the publisher and its stored rows are neither listed nor counted; stored switches keep it.
/// </summary>
public interface INotificationKinds
{
    /// <summary>Every kind registered now, in registry order.</summary>
    Task<IReadOnlyList<string>> RegisteredAsync(CancellationToken cancellationToken);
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

/// <summary>
/// The stored form of <c>User.NotificationPrefs</c>: <c>{ "off": [kinds] }</c>. Kinds the registry does not know now (an
/// addon disabled or missing) stay stored unchanged on read and write, so they are back when the addon is (D168 (9)).
/// </summary>
public static class NotificationPrefsJson
{
    public static IReadOnlySet<string> Off(string? json) => Stored(json).ToHashSet(StringComparer.Ordinal);

    /// <summary>The stored kinds in stored order without duplicates, empty for <c>null</c> or a value that is no such object.</summary>
    public static IReadOnlyList<string> Stored(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            var off = JsonNode.Parse(json)?["off"]?.AsArray().Select(n => n?.GetValue<string>()).OfType<string>() ?? [];
            return [.. off.Where(k => k.Length > 0).Distinct(StringComparer.Ordinal)];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    /// <summary>The kinds in the given order without duplicates; <c>null</c> when every kind is on.</summary>
    public static string? Serialize(IEnumerable<string> off)
    {
        ArgumentNullException.ThrowIfNull(off);
        var kinds = off.Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.Ordinal).ToList();
        return kinds.Count == 0 ? null : new JsonObject { ["off"] = new JsonArray([.. kinds.Select(k => (JsonNode?)k)]) }.ToJsonString();
    }
}
