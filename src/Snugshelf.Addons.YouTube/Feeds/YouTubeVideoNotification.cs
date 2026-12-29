using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Notifications;

namespace Snugshelf.Addons.YouTube;

/// <summary>The stored form of a <c>video</c> notification: dedupe key <c>yt:&lt;videoId&gt;</c>, payload video and channel id.</summary>
internal static class YouTubeVideoNotification
{
    public const string VideoId = "videoId";

    public const string ChannelId = "channelId";

    private const string DedupePrefix = "yt:";

    public static AddonNotificationDraft Draft(Guid userId, Guid libraryId, string videoId, string channelId) =>
        new(userId, YouTubeNames.VideoNotification, DedupePrefix + videoId, new JsonObject { [VideoId] = videoId, [ChannelId] = channelId },
            targetLibraryId: libraryId);

    /// <summary>The video of a dedupe key, <c>null</c> for a key of another form.</summary>
    public static string? VideoOf(string dedupeKey)
    {
        ArgumentNullException.ThrowIfNull(dedupeKey);
        if (!dedupeKey.StartsWith(DedupePrefix, StringComparison.Ordinal))
            return null;
        var videoId = dedupeKey[DedupePrefix.Length..];
        return YouTubeIds.IsVideoId(videoId) ? videoId : null;
    }

    /// <summary>The ids of a payload; <c>null</c> for one that is missing or malformed.</summary>
    public static (string? VideoId, string? ChannelId) Read(JsonObject payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return (Text(payload[VideoId], YouTubeIds.IsVideoId), Text(payload[ChannelId], YouTubeIds.IsChannelId));
    }

    private static string? Text(JsonNode? node, Func<string?, bool> isValid) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && isValid(text) ? text : null;
}
