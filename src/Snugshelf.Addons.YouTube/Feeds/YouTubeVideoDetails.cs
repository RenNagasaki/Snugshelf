using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Texts;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// The <c>video</c> notifications in the box (D164 (5)), resolved at read time with the recipient's link: title and details
/// <c>videoId</c>, <c>channelId</c>, <c>channelTitle</c>, <c>thumbUrl</c>. A video YouTube no longer knows is left out (the
/// notification check deletes the row). When YouTube cannot be asked or needs longer than <see cref="Budget"/>, the entry
/// stays with title <c>null</c>, only <c>videoId</c> and <c>channelId</c>, and the generic line.
/// </summary>
internal sealed partial class YouTubeVideoDetails(YouTubeLiveData live, IAddonTexts texts, TimeProvider time, ILogger<YouTubeVideoDetails> logger)
    : IAddonNotificationDetails
{
    public const string ChannelTitle = "channelTitle";

    public const string ThumbUrl = "thumbUrl";

    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(3);

    public async Task<IReadOnlyDictionary<Guid, AddonNotificationDetail>> ResolveAsync(AddonViewer viewer, string language, IReadOnlyList<AddonNotificationRow> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(rows);
        var result = new Dictionary<Guid, AddonNotificationDetail>();
        var entries = new List<(Guid Id, string VideoId, string? ChannelId)>();
        foreach (var row in rows)
        {
            if (YouTubeVideoNotification.Read(row.Payload) is (string videoId, var channelId))
                entries.Add((row.Id, videoId, channelId));
        }
        if (entries.Count == 0)
            return result;
        var answer = await LookupAsync(viewer.UserId, [.. entries.Select(e => e.VideoId).Distinct(StringComparer.Ordinal)], cancellationToken).ConfigureAwait(false);
        foreach (var (id, videoId, channelId) in entries)
        {
            if (answer is null)
                result[id] = Generic(language, videoId, channelId);
            else if (answer.Found.TryGetValue(videoId, out var video))
                result[id] = Detail(language, video);
        }
        return result;
    }

    /// <summary><c>null</c> when YouTube gave no answer in time.</summary>
    private async Task<YouTubeVideoLookup?> LookupAsync(Guid userId, IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(Budget, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return (await live.VideosAsync(userId, videoIds, linked.Token).ConfigureAwait(false)).Value;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
#pragma warning disable CA1031 // The box shows the entry with its video id whatever went wrong.
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogFailed(logger, e);
            return null;
        }
    }

    private AddonNotificationDetail Detail(string language, YouTubeVideoInfo video) => new(video.Title, new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [YouTubeVideoNotification.VideoId] = video.VideoId,
        [YouTubeVideoNotification.ChannelId] = video.ChannelId,
        [ChannelTitle] = video.ChannelTitle,
        [ThumbUrl] = YouTubeApi.ThumbnailUrl(video.VideoId),
    }, video.ChannelTitle.Length == 0
        ? texts.Format(language, YouTubeTexts.NotificationVideoGeneric)
        : texts.Format(language, YouTubeTexts.NotificationVideo,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["channel"] = video.ChannelTitle, ["title"] = video.Title }));

    private AddonNotificationDetail Generic(string language, string videoId, string? channelId)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { [YouTubeVideoNotification.VideoId] = videoId };
        if (channelId is not null)
            details[YouTubeVideoNotification.ChannelId] = channelId;
        return new AddonNotificationDetail(null, details, texts.Format(language, YouTubeTexts.NotificationVideoGeneric));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "YouTube notifications are shown without their titles")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
